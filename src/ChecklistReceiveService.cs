using System;
using System.IO;
using System.Linq;
using ServisLegko.Core.Checklist;

namespace RepairAlert;

/// <summary>
/// Приём чеклистов на компьютере менеджера (модуль «Чеклист iPhone», 2.46, шаг 4):
/// дедупликация по ключу orderId+phase+savedAt (ТЗ раздел 11) и сохранение JSON
/// в папку заявки в общей папке (ТЗ раздел 12): Заявки\ГГГГ\&lt;id&gt;_&lt;дата&gt;_&lt;модель&gt;\.
/// PDF-отчёт и раскладка фото — шаг 5.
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
