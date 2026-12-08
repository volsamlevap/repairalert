using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using SkiaSharp;

namespace ServisLegko.Core.Checklist;

/// <summary>PDF-отчёт по чеклисту (ТЗ раздел 12): чёрно-белый, A4, 1–2 страницы.
/// Создаётся на ПК менеджера автоматически после получения чеклиста «после».
/// Цвет не несёт информации: статусы словами (ОК / НЕИСПР. в рамке / —),
/// итог словами, «▲ НОВЫЙ ДЕФЕКТ» — серая заливка до 15 % и жирный шрифт.
/// Фото — оттенки серого, сжатые (SkiaSharp); видео упоминаются именами файлов.
/// Без подписей клиента и юридических формулировок (ТЗ раздел 17).</summary>
public static class ChecklistPdfBuilder
{
    private const string ServiceName = "СЕРВИС ЛЕГКО";
    /// <summary>Светло-серая заливка строки «Новый дефект» — не темнее 15 % чёрного.</summary>
    private static readonly string DefectFill = "#E2E2E2";

    private static bool _licenseSet;

    /// <summary>Сформировать PDF. fontRegularPath/fontBoldPath — TTF с кириллицей
    /// (путь передаёт платформа: на Windows это C:\Windows\Fonts\segoeui.ttf и segoeuib.ttf —
    /// само ядро к Windows не привязано). Фото, которых нет на диске, пропускаются.</summary>
    public static void Build(ChecklistResult? intake, ChecklistResult final,
        IReadOnlyList<string> intakePhotos, IReadOnlyList<string> afterPhotos,
        IReadOnlyList<string> videoNames,
        string fontRegularPath, string fontBoldPath, string outputPath)
    {
        if (!_licenseSet)
        {
            // Community License: бесплатна для компаний с выручкой до 1 млн USD в год.
            QuestPDF.Settings.License = LicenseType.Community;
            _licenseSet = true;
        }
        var fontFamily = RegisterFonts(fontRegularPath, fontBoldPath);
        var shortId = final.OrderId.Length > 8 ? final.OrderId[..8] : final.OrderId;
        var labels = intake is not null
            ? ChecklistComparison.CompareAll(intake, final)
            : new Dictionary<string, ComparisonLabel>();
        var intakePhotosBytes = PreparePhotos(intakePhotos);
        var afterPhotosBytes = PreparePhotos(afterPhotos);

        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(36);
                page.DefaultTextStyle(style => style.FontSize(10).FontFamily(fontFamily)
                    .FontColor(Colors.Black));

                page.Content().Column(column =>
                {
                    column.Spacing(8);

                    // 1. Шапка: название сервиса, номер заявки, дата, жирная линия
                    column.Item().Text(ServiceName).FontSize(16).Bold();
                    column.Item().Text($"Отчёт по чеклисту · заявка № {shortId} · " +
                                       final.SavedAt.LocalDateTime.ToString("dd.MM.yyyy HH:mm"))
                        .FontSize(10);
                    column.Item().PaddingTop(2).LineHorizontal(2).LineColor(Colors.Black);

                    // 2. Устройство
                    column.Item().Element(c => ComposeDevice(c, intake, final));

                    // 3. Таблица: пункт | приём | после | итог (диагностика первой)
                    column.Item().Element(c => ComposeTable(c, intake, final, labels));

                    // 4. Комментарии мастера
                    if (!string.IsNullOrWhiteSpace(intake?.MasterComment))
                        column.Item().Text("Комментарий мастера при приёме: " + intake.MasterComment);
                    if (!string.IsNullOrWhiteSpace(final.MasterComment))
                        column.Item().Text("Комментарий мастера после ремонта: " + final.MasterComment);

                    // 5. Фото (миниатюры, ч/б) и видео (именами файлов)
                    if (intakePhotosBytes.Count > 0)
                        column.Item().Element(c => ComposePhotos(c, "Фото при приёме", intakePhotosBytes));
                    if (afterPhotosBytes.Count > 0)
                        column.Item().Element(c => ComposePhotos(c, "Фото после ремонта", afterPhotosBytes));
                    if (videoNames.Count > 0)
                        column.Item().Text("Видео (в папке заявки): " + string.Join(", ", videoNames))
                            .FontSize(9);
                });
            });
        }).GeneratePdf(outputPath);
    }

    /// <summary>Регистрирует TTF и возвращает имя семейства, под которым
    /// шрифт будет доступен в документе (читаем настоящее имя через SkiaSharp).</summary>
    private static string RegisterFonts(string regularPath, string boldPath)
    {
        using var regularStream = File.OpenRead(regularPath);
        QuestPDF.Drawing.FontManager.RegisterFont(regularStream);
        if (!string.Equals(regularPath, boldPath, StringComparison.OrdinalIgnoreCase))
        {
            using var boldStream = File.OpenRead(boldPath);
            QuestPDF.Drawing.FontManager.RegisterFont(boldStream);
        }
        using var typeface = SKTypeface.FromFile(regularPath);
        return typeface?.FamilyName ?? "Segoe UI";
    }

    private static void ComposeDevice(IContainer container, ChecklistResult? intake, ChecklistResult final)
    {
        var device = final.Device;
        var lines = new List<string>();
        var model = device.Model;
        if (device.Color.Length > 0) model += (model.Length > 0 ? ", " : "") + device.Color;
        if (device.Memory.Length > 0) model += (model.Length > 0 ? ", " : "") + device.Memory;
        if (model.Length > 0) lines.Add("Устройство: " + model);
        if (device.Imei.Length > 0) lines.Add("IMEI / серийный номер: " + device.Imei);
        // Влага двумя строками (2.47): внешние признаки — из приёмки,
        // статус самих датчиков — из проверки перед выдачей
        if (intake?.Device.LiquidIndicator is LiquidIndicatorNames.Signs or LiquidIndicatorNames.NoSigns)
            lines.Add("Внешние признаки влаги (приёмка): " +
                      (intake.Device.LiquidIndicator == LiquidIndicatorNames.Signs ? "есть" : "нет"));
        lines.Add("Датчики влаги (перед выдачей): " + (device.LiquidIndicator switch
        {
            LiquidIndicatorNames.Clean => "не сработали",
            LiquidIndicatorNames.Triggered => "сработали",
            _ => "не актуально (ремонт без вскрытия)"
        }));
        var batteryBefore = intake?.Device.BatteryPercent;
        var batteryAfter = device.BatteryPercent;
        if (batteryBefore is not null || batteryAfter is not null)
            lines.Add("АКБ: " + (batteryBefore?.ToString() ?? "—") + " % → " +
                      (batteryAfter?.ToString() ?? "—") + " %");
        if (device.Accessories.Length > 0) lines.Add("Комплектность: " + device.Accessories);
        if (final.Master.Length > 0) lines.Add("Мастер: " + final.Master);

        container.Column(column =>
        {
            foreach (var line in lines)
                column.Item().Text(line);
        });
    }

    private static void ComposeTable(IContainer container, ChecklistResult? intake,
        ChecklistResult final, Dictionary<string, ComparisonLabel> labels)
    {
        var intakeById = intake?.Items.ToDictionary(item => item.Id, StringComparer.Ordinal)
                         ?? new Dictionary<string, ChecklistItemResult>();

        container.Table(table =>
        {
            table.ColumnsDefinition(columns =>
            {
                columns.RelativeColumn(4.2f); // пункт
                columns.RelativeColumn(1.7f); // приём
                columns.RelativeColumn(1.7f); // после
                columns.RelativeColumn(2.0f); // итог
            });

            table.Header(header =>
            {
                header.Cell().Element(HeaderCell).Text("Пункт").Bold();
                header.Cell().Element(HeaderCell).AlignCenter().Text("Приём").Bold();
                header.Cell().Element(c => HeaderCell(c).BorderLeft(0.5f).BorderColor(Colors.Black))
                    .AlignCenter().Text("После").Bold();
                header.Cell().Element(HeaderCell).AlignCenter().Text("Итог").Bold();
            });

            foreach (var item in final.Items)
            {
                var label = labels.GetValueOrDefault(item.Id);
                var isDefect = label == ComparisonLabel.NewDefect;
                intakeById.TryGetValue(item.Id, out var intakeItem);

                IContainer CellStyle(IContainer c)
                {
                    c = c.BorderBottom(0.5f).BorderColor(Colors.Black)
                        .PaddingVertical(3).PaddingHorizontal(4);
                    if (isDefect) c = c.Background(DefectFill);
                    return c;
                }

                // Пункт: название + части при ✕ + комментарий мастера к пункту
                table.Cell().Element(CellStyle).Column(cellColumn =>
                {
                    var title = cellColumn.Item().Text(item.Title).FontSize(9);
                    if (isDefect) title.Bold();
                    if (item.FailedParts is { Count: > 0 })
                        cellColumn.Item().Text(string.Join(", ", item.FailedParts)).FontSize(8.5f).Italic();
                    if (!string.IsNullOrWhiteSpace(item.Comment))
                        cellColumn.Item().Text(item.Comment).FontSize(8.5f).Italic();
                });
                table.Cell().Element(CellStyle).AlignCenter().AlignMiddle()
                    .Element(c => StatusMark(c, intakeItem?.StateValue() ?? ItemState.Empty, isDefect));
                // граница «было | стало»: колонка «После» отделена вертикальной линией (2.47)
                table.Cell().Element(c => CellStyle(c).BorderLeft(0.5f).BorderColor(Colors.Black))
                    .AlignCenter().AlignMiddle()
                    .Element(c => StatusMark(c, item.StateValue(), isDefect));
                table.Cell().Element(CellStyle).AlignCenter().AlignMiddle()
                    .Element(c => OutcomeMark(c, label, isDefect));
            }
        });
    }

    private static IContainer HeaderCell(IContainer container) => container
        .BorderBottom(1).BorderColor(Colors.Black)
        .PaddingVertical(3).PaddingHorizontal(4).DefaultTextStyle(s => s.FontSize(9));

    /// <summary>Статус словами: ОК · НЕИСПР. (в рамке, жирным) · — . Цвет не используется.</summary>
    private static void StatusMark(IContainer container, ItemState state, bool defectRow)
    {
        switch (state)
        {
            case ItemState.Ok:
                container.Text("ОК").FontSize(9);
                break;
            case ItemState.Bad:
                container.Border(1).BorderColor(Colors.Black).PaddingHorizontal(3).PaddingVertical(1)
                    .Text("НЕИСПР.").FontSize(9).Bold();
                break;
            default:
                container.Text("—").FontSize(9);
                break;
        }
    }

    private static void OutcomeMark(IContainer container, ComparisonLabel label, bool defectRow)
    {
        // «Не устранено» не печатаем (2.47): пункт могло и не требоваться чинить,
        // а «НЕИСПР.» в обеих колонках и так видно
        var text = label switch
        {
            ComparisonLabel.Fixed => "Устранено",
            ComparisonLabel.NewDefect => "▲ НОВЫЙ ДЕФЕКТ",
            _ => ""
        };
        if (text.Length == 0)
            container.Text("");
        else if (label == ComparisonLabel.NewDefect)
            container.Text(text).FontSize(9).Bold();
        else
            container.Text(text).FontSize(9);
    }

    private static void ComposePhotos(IContainer container, string title, List<byte[]> photos)
    {
        container.Column(column =>
        {
            column.Item().Text(title).FontSize(10).Bold();
            column.Item().Row(row =>
            {
                row.Spacing(6);
                foreach (var photo in photos.Take(6))
                    row.RelativeItem().AspectRatio(4f / 3f).Image(photo).FitArea();
            });
            if (photos.Count > 6)
                column.Item().Text($"…и ещё {photos.Count - 6} фото в папке заявки").FontSize(9);
        });
    }

    /// <summary>Фото → оттенки серого + сжатие (ТЗ раздел 12). Битые файлы пропускаются.</summary>
    private static List<byte[]> PreparePhotos(IReadOnlyList<string> paths)
    {
        var result = new List<byte[]>();
        foreach (var path in paths)
        {
            try
            {
                var bytes = PreparePhoto(path);
                if (bytes is not null) result.Add(bytes);
            }
            catch { /* битый файл не должен ломать отчёт */ }
        }
        return result;
    }

    private static readonly float[] GrayscaleMatrix =
    {
        0.299f, 0.587f, 0.114f, 0, 0,
        0.299f, 0.587f, 0.114f, 0, 0,
        0.299f, 0.587f, 0.114f, 0, 0,
        0, 0, 0, 1, 0
    };

    private static byte[]? PreparePhoto(string path)
    {
        if (!File.Exists(path)) return null;
        using var input = File.OpenRead(path);
        using var bitmap = SKBitmap.Decode(input);
        if (bitmap is null) return null;
        const int maxSide = 640; // миниатюра: маленькая, но читаемая
        var scale = Math.Min(1f, maxSide / (float)Math.Max(bitmap.Width, bitmap.Height));
        var width = Math.Max(1, (int)(bitmap.Width * scale));
        var height = Math.Max(1, (int)(bitmap.Height * scale));
        using var resized = bitmap.Resize(new SKImageInfo(width, height),
            new SKSamplingOptions(SKFilterMode.Linear));
        if (resized is null) return null;
        using var gray = new SKBitmap(new SKImageInfo(width, height));
        using (var canvas = new SKCanvas(gray))
        using (var paint = new SKPaint { ColorFilter = SKColorFilter.CreateColorMatrix(GrayscaleMatrix) })
            canvas.DrawBitmap(resized, 0, 0, paint);
        using var image = SKImage.FromBitmap(gray);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 72);
        return data.ToArray();
    }
}
