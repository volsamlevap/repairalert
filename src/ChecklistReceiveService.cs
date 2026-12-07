using System;
using System.IO;
using System.Linq;
using ServisLegko.Core.Checklist;

namespace RepairAlert;

/// <summary>
/// Приём чеклистов на компьютере менеджера (модуль «Чеклист iPhone», 2.46, шаг 4):
/// дедупликация по ключу orderId+phase+savedAt (ТЗ раздел 11) и сохранение JSON
/// в папку заявки в общей папке (ТЗ раздел 12): Заявки\ГГГГ\&lt;id&gt;_&lt;дата&gt;_&lt;модель&gt;\.
/// Фото/видео пачек чеклиста раскладываются по photos\intake | photos\after | video (шаг 5a),
/// PDF-отчёт — шаг 5b.
/// </summary>
internal static class ChecklistReceiveService
{
    private static ReceivedChecklistStore? _dedup;

    private static ReceivedChecklistStore Dedup => _dedup ??= new ReceivedChecklistStore(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RepairAlert", "Checklists", "Received"));

    /// <summary>Зарегистрировать ключ; false — дубликат, обрабатывать не надо.
    /// При сбое журнала обрабатываем повторно: дубль файла лучше потери данных.</summary>
    public static bool TryRegister(string key)
    {
        try { return Dedup.TryRegister(key); }
        catch (Exception ex)
        {
            AppLog.Error("Журнал полученных чеклистов недоступен", ex);
            return true;
        }
    }

    /// <summary>Папка заявки; если для этой заявки папка уже есть (приёмка пришла раньше) —
    /// возвращается она же, чтобы приёмка и «после» лежали вместе.</summary>
    public static string OrderFolder(string orderId, DateTime? createdAt, string? model)
    {
        var existing = FindExistingOrderFolder(orderId);
        if (existing is not null) return existing;
        var date = createdAt ?? DateTime.Now;
        var name = ShortId(orderId) + "_" + date.ToString("dd-MM-yyyy") + "_" + SanitizeModel(model);
        return Path.Combine(StoragePaths.RootFolder, "Заявки", date.ToString("yyyy"), name);
    }

    /// <summary>Сохранить чеклист в папку заявки: checklist_intake.json / checklist_final.json.
    /// Возвращает папку. Запись атомарная.</summary>
    public static string SaveChecklist(ChecklistResult result, DateTime? jobCreatedAt, string? jobDevice)
    {
        var model = result.Device.Model.Length > 0 ? result.Device.Model : jobDevice ?? "";
        var folder = OrderFolder(result.OrderId, jobCreatedAt, model);
        Directory.CreateDirectory(folder);
        var fileName = result.Phase == ChecklistPhaseNames.Final
            ? "checklist_final.json"
            : "checklist_intake.json";
        AtomicFileStore.WriteAllText(Path.Combine(folder, fileName), ChecklistJson.Serialize(result));
        return folder;
    }

    /// <summary>Скопировать файл чеклиста в папку заявки: photos\intake | photos\after | video
    /// (ТЗ раздел 12). Возвращает папку заявки. Оригинал остаётся в «Полученных файлах».</summary>
    public static string SaveMediaFile(string orderId, string phase, string filePath,
        DateTime? jobCreatedAt, string? jobDevice)
    {
        var folder = OrderFolder(orderId, jobCreatedAt, jobDevice);
        var extension = Path.GetExtension(filePath).ToLowerInvariant();
        var isVideo = VideoExtensions.Contains(extension);
        var targetDir = isVideo
            ? Path.Combine(folder, "video")
            : Path.Combine(folder, "photos", phase == ChecklistPhaseNames.Final ? "after" : "intake");
        Directory.CreateDirectory(targetDir);
        var name = Path.GetFileName(filePath);
        var target = Path.Combine(targetDir, name);
        // то же имя — не затираем: добавляем суффикс
        var suffix = 1;
        while (File.Exists(target))
        {
            suffix++;
            target = Path.Combine(targetDir, Path.GetFileNameWithoutExtension(name) + "_" + suffix + extension);
        }
        File.Copy(filePath, target);
        return folder;
    }

    private static readonly string[] VideoExtensions = { ".mov", ".mp4", ".m4v", ".avi", ".mkv", ".3gp" };
    private static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".heic", ".webp", ".bmp" };

    /// <summary>PDF-отчёт по заявке (ТЗ раздел 12): читает checklist_intake/final.json,
    /// фото и видео из папки заявки и создаёт Отчёт_&lt;id8&gt;.pdf рядом. Возвращает путь
    /// или null, если папки/финального чеклиста нет. Исключения не глотает — зовущий логирует.</summary>
    public static string? BuildPdfReport(string orderId)
    {
        var folder = FindExistingOrderFolder(orderId);
        if (folder is null) return null;
        var final = ChecklistJson.Deserialize(
            AtomicFileStore.ReadAllText(Path.Combine(folder, "checklist_final.json")) ?? "");
        if (final is null) return null;
        var intakeText = AtomicFileStore.ReadAllText(Path.Combine(folder, "checklist_intake.json"));
        var intake = intakeText is null ? null : ChecklistJson.Deserialize(intakeText);
        var photosIntake = ListFiles(Path.Combine(folder, "photos", "intake"), ImageExtensions);
        var photosAfter = ListFiles(Path.Combine(folder, "photos", "after"), ImageExtensions);
        var videos = ListFiles(Path.Combine(folder, "video"), VideoExtensions)
            .Select(Path.GetFileName).OfType<string>().ToList();
        var shortId = orderId.Length > 8 ? orderId[..8] : orderId;
        var pdfPath = Path.Combine(folder, "Отчёт_" + shortId + ".pdf");
        var fontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        ChecklistPdfBuilder.Build(intake, final, photosIntake, photosAfter, videos,
            Path.Combine(fontsDir, "segoeui.ttf"), Path.Combine(fontsDir, "segoeuib.ttf"), pdfPath);
        return pdfPath;
    }

    private static List<string> ListFiles(string directory, string[] extensions)
    {
        if (!Directory.Exists(directory)) return new List<string>();
        return Directory.EnumerateFiles(directory)
            .Where(path => extensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>order.json — метаданные заявки рядом с чеклистами (ТЗ раздел 12).</summary>
    public static void SaveOrderInfo(string folder, string orderId, string text, string client,
        string device, string serial, bool urgent, DateTime receivedAt, DateTime startedAt,
        DateTime completedAt, string comment)
    {
        var info = new OrderInfo
        {
            OrderId = orderId,
            Text = text,
            Client = client,
            Device = device,
            Serial = serial,
            Urgent = urgent,
            ReceivedAt = receivedAt,
            StartedAt = startedAt,
            CompletedAt = completedAt,
            Comment = comment
        };
        AtomicFileStore.WriteAllText(Path.Combine(folder, "order.json"),
            System.Text.Json.JsonSerializer.Serialize(info, OrderInfoJson));
    }

    private static readonly System.Text.Json.JsonSerializerOptions OrderInfoJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
    };

    private sealed class OrderInfo
    {
        public string OrderId { get; set; } = "";
        public string Text { get; set; } = "";
        public string Client { get; set; } = "";
        public string Device { get; set; } = "";
        public string Serial { get; set; } = "";
        public bool Urgent { get; set; }
        public DateTime ReceivedAt { get; set; }
        public DateTime StartedAt { get; set; }
        public DateTime CompletedAt { get; set; }
        public string Comment { get; set; } = "";
    }

    private static string? FindExistingOrderFolder(string orderId)
    {
        try
        {
            var root = Path.Combine(StoragePaths.RootFolder, "Заявки");
            if (!Directory.Exists(root)) return null;
            var prefix = ShortId(orderId) + "_";
            foreach (var yearDir in Directory.EnumerateDirectories(root))
            {
                var found = Directory.EnumerateDirectories(yearDir, prefix + "*").FirstOrDefault();
                if (found is not null) return found;
            }
        }
        catch { }
        return null;
    }

    /// <summary>Идентификаторы заявок — guid; в имени папки — первые 8 знаков,
    /// как короткий номер (пример ТЗ «1042_30-11-2026_iPhone14Pro»).</summary>
    private static string ShortId(string orderId) =>
        orderId.Length > 8 ? orderId[..8] : Sanitize(orderId);

    private static string SanitizeModel(string? model)
    {
        if (string.IsNullOrWhiteSpace(model)) return "устройство";
        var invalid = Path.GetInvalidFileNameChars();
        var chars = model.Trim()
            .Where(ch => !invalid.Contains(ch))
            .Select(ch => ch == ' ' ? '_' : ch)
            .ToArray();
        var clean = new string(chars);
        return clean.Length > 0 ? clean : "устройство";
    }

    private static string Sanitize(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = value.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray();
        return new string(chars);
    }
}
