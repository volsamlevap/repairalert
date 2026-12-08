using ServisLegko.Core;
using ServisLegko.Core.Checklist;

var root = Path.Combine(Path.GetTempPath(), "ChecklistTests_" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);

void Check(bool condition, string message)
{
    if (!condition) throw new Exception("ПРОВАЛ: " + message);
    Console.WriteLine("  OK   " + message);
}

// === Раздел 4: набор по умолчанию — 18 пунктов в 7 группах ===
Console.WriteLine("1. Конфиг по умолчанию");
var config = ChecklistConfigStore.CreateDefault();
Check(config.Groups.Count == 7, "семь групп");
Check(config.AllItems().Count() == 18, "18 пунктов");
var diag = config.DiagGroup;
Check(diag is not null && diag.Id == "diag" && diag.Title == "Диагностика устройства" &&
      diag.Mandatory && !diag.BulkOk, "диагностика — первая, обязательная, без «Всё исправно»");
Check(config.Groups[0].Id == "diag", "диагностика идёт первой группой");
Check(config.FindItem("diag.reboot") is { AllowNa: false }, "у «Перезагрузки» нельзя выбрать «—»");
Check(config.FindItem("cam.all") is { HasParts: true } camAll &&
      camAll.Parts!.SequenceEqual(new[] { "Основная", "Ультраширик", "Телефото", "Фронтальная" }),
    "камеры — составной пункт с четырьмя частями");
Check(config.FindItem("cam.mic") is { HasParts: true } camMic &&
      camMic.Parts!.SequenceEqual(new[] { "Нижний", "Фронтальный", "Задний" }),
    "микрофоны — составной пункт с тремя частями");
Check(config.FindItem("cam.all")!.Info.Length > 0 && config.FindItem("cam.mic")!.Info.Length > 0,
    "у камер и микрофонов есть подсказка «i»");
Check(config.AllItems().All(item => !item.Id.Contains("network") && !item.Title.Contains("Найти")),
    "пунктов «Сеть/связь» и «Найти iPhone» нет (ТЗ раздел 17)");
Check(config.AllItems().Select(item => item.Id).Distinct().Count() == 18, "id пунктов уникальны");

// === Загрузка checklist.config.json: нет файла — создаётся, повреждён — восстанавливается ===
var configPath = Path.Combine(root, "checklist.config.json");
var loaded = ChecklistConfigStore.LoadOrCreateDefault(configPath);
Check(File.Exists(configPath) && loaded.AllItems().Count() == 18,
    "отсутствующий файл конфига создаётся с набором по умолчанию");
loaded.Groups[1].Title = "Внешний вид (правлено)";
File.WriteAllText(configPath, System.Text.Json.JsonSerializer.Serialize(loaded));
var reloaded = ChecklistConfigStore.LoadOrCreateDefault(configPath);
Check(reloaded.Groups[1].Title == "Внешний вид (правлено)" && reloaded.AllItems().Count() == 18,
    "правленный файл читается обратно — сопоставление по id, правки списка не ломают загрузку");
File.WriteAllText(configPath, "{ обрыв записи");
var recovered = ChecklistConfigStore.LoadOrCreateDefault(configPath);
Check(recovered.AllItems().Count() == 18 && recovered.Groups[1].Title == "Внешний вид",
    "повреждённый конфиг заменяется набором по умолчанию");

// миграция v1 → v2 (2.46): обновляются подсказки «Детали и обслуживание», «Журналы сбоев», Face ID
var v1 = ChecklistConfigStore.CreateDefault();
v1.Version = 1;
v1.FindItem("diag.parts")!.Hint = "старая подсказка";
v1.FindItem("diag.parts")!.CommentHint = "";
v1.FindItem("screen.biometric")!.Hint = "";
var v1Path = Path.Combine(root, "config-v1.json");
File.WriteAllText(v1Path, System.Text.Json.JsonSerializer.Serialize(v1,
    new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase }));
var migrated = ChecklistConfigStore.LoadOrCreateDefault(v1Path);
Check(migrated.Version == 2 &&
      migrated.FindItem("diag.parts")!.Hint.Contains("не ремонтировался") &&
      migrated.FindItem("diag.parts")!.CommentHint.Contains("запчасти") &&
      migrated.FindItem("diag.crash")!.Hint.Contains("ошибок нет") &&
      migrated.FindItem("screen.biometric")!.Hint.Contains("Защита украденного"),
    "конфиг v1 мигрирует до v2: подсказки диагностики обновлены, файл перезаписан");
Check(migrated.Groups.Count == 7 && migrated.AllItems().Count() == 18,
    "миграция не трогает состав пунктов");

// === Раздел 6: порядок диагностики и блокировки групп ===
Console.WriteLine("2. Порядок диагностики и блокировки");
var states = new Dictionary<string, ItemState>(StringComparer.Ordinal);
Check(ChecklistRules.IsGroupEnabled(config, states, config.Groups[0]), "диагностика доступна сразу");
Check(!ChecklistRules.IsGroupEnabled(config, states, config.Groups[1]),
    "остальные группы неактивны, пока диагностика не заполнена");
Check(ChecklistRules.IsItemEnabled(config, states, config.FindItem("diag.reboot")!),
    "первый пункт диагностики доступен");
Check(!ChecklistRules.IsItemEnabled(config, states, config.FindItem("diag.parts")!),
    "второй пункт диагностики ждёт первый (порядок 1 → 2 → 3)");
states["diag.reboot"] = ItemState.Ok;
Check(ChecklistRules.IsItemEnabled(config, states, config.FindItem("diag.parts")!) &&
      !ChecklistRules.IsItemEnabled(config, states, config.FindItem("diag.crash")!),
    "после первого пункта доступен второй, третий ещё ждёт");
states["diag.parts"] = ItemState.Ok;
states["diag.crash"] = ItemState.Na;
Check(ChecklistRules.DiagComplete(config, states) &&
      ChecklistRules.IsGroupEnabled(config, states, config.Groups[1]),
    "после трёх пунктов диагностики остальные группы активны");

// === Раздел 6: «Всё исправно» ===
Check(!ChecklistRules.ApplyAllOk(config.Groups[0], states),
    "«Всё исправно» на диагностику не действует");
states["body.frame"] = ItemState.Bad;
Check(ChecklistRules.ApplyAllOk(config.Groups[1], states), "«Всё исправно» разрешено на внешнем виде");
Check(states["body.frame"] == ItemState.Bad && states["body.back"] == ItemState.Ok &&
      states["body.camglass"] == ItemState.Ok,
    "«Всё исправно» ставит ✓ только непомеченным пунктам");

// === Раздел 6: «Устройство не включается» ===
var deadStates = new Dictionary<string, ItemState>(StringComparer.Ordinal);
ChecklistRules.ApplyDeviceDead(config, deadStates);
Check(deadStates["diag.reboot"] == ItemState.Bad, "«не включается»: перезагрузка — ✕");
Check(deadStates["diag.parts"] == ItemState.Na && deadStates["diag.crash"] == ItemState.Na,
    "«не включается»: остальная диагностика — «—»");
Check(deadStates["screen.touch"] == ItemState.Na && deadStates["power.wired"] == ItemState.Na &&
      deadStates["cam.all"] == ItemState.Na && deadStates["ctrl.buttons"] == ItemState.Na,
    "«не включается»: функциональные пункты — «—»");
Check(!deadStates.ContainsKey("body.frame") && !deadStates.ContainsKey("body.back"),
    "«не включается»: внешний вид не трогается, мастер отмечает вручную");

// === Раздел 6: сохранение приёмки только без пустых пунктов ===
Check(!ChecklistRules.CanSaveIntake(config, deadStates), "при пустых пунктах сохранить нельзя");
var fullStates = config.AllItems().ToDictionary(item => item.Id, _ => ItemState.Ok, StringComparer.Ordinal);
Check(ChecklistRules.CanSaveIntake(config, fullStates), "все пункты отмечены — сохранить можно");
Check(ChecklistRules.IsBatteryValid(null) && ChecklistRules.IsBatteryValid(87) &&
      !ChecklistRules.IsBatteryValid(0) && !ChecklistRules.IsBatteryValid(101),
    "ёмкость АКБ: пусто или 1–100");

// === Раздел 7: таблица сравнения ===
Console.WriteLine("3. Сравнение «приёмка → после ремонта»");
Check(ChecklistComparison.Compare(ItemState.Bad, ItemState.Ok) == ComparisonLabel.Fixed,
    "было ✕ → стало ✓: Устранено");
Check(ChecklistComparison.Compare(ItemState.Bad, ItemState.Bad) == ComparisonLabel.NotFixed,
    "было ✕ → осталось ✕: метка NotFixed (без текста — см. ниже)");
Check(ChecklistComparison.Compare(ItemState.Ok, ItemState.Bad) == ComparisonLabel.NewDefect,
    "было ✓ → стало ✕: Новый дефект");
Check(ChecklistComparison.Compare(ItemState.Ok, ItemState.Ok) == ComparisonLabel.None,
    "было ✓ → осталось ✓: без метки");
Check(ChecklistComparison.Compare(ItemState.Na, ItemState.Bad) == ComparisonLabel.None &&
      ChecklistComparison.Compare(ItemState.Na, ItemState.Ok) == ComparisonLabel.None,
    "«—» на приёмке: без метки при любом результате");
Check(ChecklistComparison.Compare(ItemState.Empty, ItemState.Bad) == ComparisonLabel.None,
    "нет приёмки: без метки");
Check(ChecklistComparison.RequiresComment(ComparisonLabel.NewDefect) &&
      !ChecklistComparison.RequiresComment(ComparisonLabel.Fixed) &&
      !ChecklistComparison.RequiresComment(ComparisonLabel.NotFixed),
    "комментарий обязателен только у «Нового дефекта»");
Check(ChecklistComparison.Title(ComparisonLabel.Fixed) == "Устранено" &&
      ChecklistComparison.Title(ComparisonLabel.NewDefect) == "Новый дефект" &&
      // 2.47: «Не устранено» без текста — пункт могло и не требоваться чинить,
      // отдельный статус сбивал мастера; «НЕИСПР.» видно в обеих колонках
      ChecklistComparison.Title(ComparisonLabel.NotFixed) == "",
    "подписи меток нейтральные; «Не устранено» не показывается");

// === Раздел 6: блокировка «Завершить заявку» ===
ChecklistResult ResultFor(string phase, Dictionary<string, ItemState> map,
    Dictionary<string, string>? comments = null) => new()
{
    OrderId = "job-1042", Phase = phase, SavedAt = new DateTimeOffset(2026, 11, 30, 14, 5, 22, TimeSpan.FromHours(3)),
    Master = "А.", Items = ChecklistRules.BuildItems(config, map, comments)
};
var intakeMap = config.AllItems().ToDictionary(item => item.Id, _ => ItemState.Ok, StringComparer.Ordinal);
intakeMap["diag.crash"] = ItemState.Bad;
intakeMap["screen.image"] = ItemState.Bad;
var intake = ResultFor(ChecklistPhaseNames.Intake, intakeMap);
var finalMap = config.AllItems().ToDictionary(item => item.Id, _ => ItemState.Ok, StringComparer.Ordinal);
finalMap["power.wireless"] = ItemState.Bad; // было ✓ → стало ✕: новый дефект
var finalNoComment = ResultFor(ChecklistPhaseNames.Final, finalMap);
var reasonEmpty = ChecklistComparison.FinalBlockReason(intake, ResultFor(ChecklistPhaseNames.Final,
    config.AllItems().ToDictionary(item => item.Id, item => item.Id == "cam.flash" ? ItemState.Empty : ItemState.Ok, StringComparer.Ordinal)));
Check(reasonEmpty is not null && reasonEmpty.Contains("Вспышка"), "пустой пункт блокирует завершение с причиной");
var reasonDefect = ChecklistComparison.FinalBlockReason(intake, finalNoComment);
Check(reasonDefect is not null && reasonDefect.Contains("Беспроводная зарядка"),
    "новый дефект без комментария блокирует завершение с причиной");
var finalWithComment = ResultFor(ChecklistPhaseNames.Final, finalMap,
    new Dictionary<string, string> { ["power.wireless"] = "повреждение катушки при сборке" });
Check(ChecklistComparison.FinalBlockReason(intake, finalWithComment) is null,
    "все отметки и комментарий к дефекту — завершить можно");
var labels = ChecklistComparison.CompareAll(intake, finalWithComment);
Check(labels["diag.crash"] == ComparisonLabel.Fixed && labels["screen.image"] == ComparisonLabel.Fixed &&
      labels["power.wireless"] == ComparisonLabel.NewDefect && labels["body.frame"] == ComparisonLabel.None,
    "метки по пунктам расставляются верно");
Check(ChecklistComparison.FinalBlockReason(null, finalWithComment) is null,
    "старая заявка без приёмки завершается без сравнения (ТЗ раздел 3)");

// === Раздел 10.2: сериализация результата ===
Console.WriteLine("4. Сериализация результата");
var result = ResultFor(ChecklistPhaseNames.Intake, intakeMap,
    new Dictionary<string, string> { ["diag.crash"] = "panic-full от 28.11, 2 шт." });
result.Items.First(item => item.Id == "cam.all").FailedParts = new List<string> { "Фронтальная" };
result.Device = new ChecklistDevice
{
    Model = "iPhone 14 Pro", Imei = "356789012345678", BatteryPercent = 87,
    LiquidIndicator = LiquidIndicatorNames.Clean, Accessories = "чехол, плёнка"
};
result.MasterComment = null;
result.MediaCount = new ChecklistMediaCount { Photos = 4, Videos = 0 };
var json = ChecklistJson.Serialize(result);
Check(json.Contains("\"orderId\": \"job-1042\"") && json.Contains("\"phase\": \"intake\"") &&
      json.Contains("\"failedParts\":") && json.Contains("\"masterComment\": null") &&
      json.Contains("\"batteryPercent\": 87") && json.Contains("\"liquidIndicator\": \"clean\""),
    "JSON совпадает со схемой ТЗ (camelCase, masterComment null)");
var parsed = ChecklistJson.Deserialize(json);
Check(parsed is not null && parsed.Items.Count == 18 &&
      parsed.FindItem("diag.crash")!.State == "bad" &&
      parsed.FindItem("diag.crash")!.Comment == "panic-full от 28.11, 2 шт." &&
      parsed.FindItem("cam.all")!.FailedParts!.SequenceEqual(new[] { "Фронтальная" }) &&
      parsed.Device.Model == "iPhone 14 Pro" && parsed.SavedAt == result.SavedAt,
    "результат переживает сериализацию целиком: id, title, state, комментарии, части, устройство");
Check(parsed!.Items.Any(item => item.Title == "Журналы сбоев (краш-репорты)"),
    "title хранится на момент заполнения — правки конфига не ломают старые отчёты");
Check(ChecklistJson.Deserialize("{ битый json") is null && ChecklistJson.Deserialize("") is null,
    "повреждённый JSON не роняет разбор");

// === Раздел 6: черновик переживает закрытие ===
Console.WriteLine("5. Черновик и идемпотентность");
var drafts = new ChecklistDraftStore(Path.Combine(root, "drafts"));
drafts.Save(result);
var restored = drafts.Load("job-1042", ChecklistPhaseNames.Intake);
Check(restored is not null && restored.FindItem("diag.crash")!.State == "bad" &&
      restored.Device.BatteryPercent == 87,
    "черновик сохраняется атомарно и читается обратно");
drafts.Delete("job-1042", ChecklistPhaseNames.Intake);
Check(drafts.Load("job-1042", ChecklistPhaseNames.Intake) is null, "черновик удаляется");

// === Раздел 11: идемпотентность по orderId + phase + savedAt ===
var received = new ReceivedChecklistStore(Path.Combine(root, "received"));
var key = result.DeduplicationKey();
Check(received.TryRegister(key), "первая копия чеклиста принимается");
Check(!received.TryRegister(key), "дубликат по orderId+phase+savedAt отбрасывается");
var sameKeyReloaded = new ReceivedChecklistStore(Path.Combine(root, "received"));
Check(!sameKeyReloaded.TryRegister(key), "журнал полученных переживает перезапуск программы");
var otherPhase = new ReceivedChecklistStore(Path.Combine(root, "received"));
Check(otherPhase.TryRegister(ChecklistIdempotency.Key("job-1042", ChecklistPhaseNames.Final, result.SavedAt)),
    "другая фаза той же заявки — не дубликат");

// === Раздел 12: PDF-отчёт (чёрно-белый, внутренний) ===
Console.WriteLine("6. PDF-отчёт");
var fontRegular = @"C:\Windows\Fonts\segoeui.ttf";
var fontBold = @"C:\Windows\Fonts\segoeuib.ttf";
Check(File.Exists(fontRegular) && File.Exists(fontBold), "шрифты Windows с кириллицей для PDF найдены");
// цветное фото для миниатюры — в PDF должно уйти в оттенках серого
var photoPath = Path.Combine(root, "photo.jpg");
using (var testBitmap = new SkiaSharp.SKBitmap(800, 600))
{
    using (var canvas = new SkiaSharp.SKCanvas(testBitmap))
    {
        canvas.Clear(SkiaSharp.SKColors.Red);
        canvas.DrawRect(100, 100, 300, 200, new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.Blue });
    }
    using var testImage = SkiaSharp.SKImage.FromBitmap(testBitmap);
    using var testData = testImage.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90);
    File.WriteAllBytes(photoPath, testData.ToArray());
}
var finalPdf = ResultFor(ChecklistPhaseNames.Final, finalMap,
    new Dictionary<string, string> { ["power.wireless"] = "разъём забит, чистка не помогла" });
finalPdf.Device = new ChecklistDevice
{
    Model = "iPhone 14 Pro", Color = "фиолетовый", Memory = "256 ГБ",
    Imei = "356789012345678", BatteryPercent = 100, LiquidIndicator = LiquidIndicatorNames.Clean
};
finalPdf.MasterComment = "заменил аккумулятор";
result.MasterComment = "клиент предупреждён о царапинах на крышке";
var pdfPath = Path.Combine(root, "Отчёт_job-1042.pdf");
ChecklistPdfBuilder.Build(result, finalPdf, new[] { photoPath }, Array.Empty<string>(),
    new[] { "clip_1.mov" }, fontRegular, fontBold, pdfPath);
var pdfBytes = File.ReadAllBytes(pdfPath);
Check(pdfBytes.Length > 10_000, "PDF создан и не пустой");
Check(pdfBytes.Take(4).SequenceEqual(new byte[] { (byte)'%', (byte)'P', (byte)'D', (byte)'F' }),
    "файл — валидный PDF (сигнатура %PDF)");
var pdfNoIntake = Path.Combine(root, "Отчёт_без_приёмки.pdf");
ChecklistPdfBuilder.Build(null, finalPdf, Array.Empty<string>(), Array.Empty<string>(),
    Array.Empty<string>(), fontRegular, fontBold, pdfNoIntake);
Check(File.Exists(pdfNoIntake) && new FileInfo(pdfNoIntake).Length > 5_000,
    "PDF строится и для старой заявки без приёмки, и без фото");
File.WriteAllText(Path.Combine(root, "broken.jpg"), "это не картинка");
var pdfBroken = Path.Combine(root, "Отчёт_битое_фото.pdf");
ChecklistPdfBuilder.Build(result, finalPdf,
    new[] { Path.Combine(root, "broken.jpg"), Path.Combine(root, "missing.png") },
    Array.Empty<string>(), Array.Empty<string>(), fontRegular, fontBold, pdfBroken);
Check(File.Exists(pdfBroken), "битые и отсутствующие фото пропускаются, отчёт создаётся");

// === Графический ключ Android (2.47): кодировка в поле пароля ===
Console.WriteLine("7. Графический ключ (pattern:)");
var wire = PatternLockCode.Encode(new[] { 1, 2, 5, 8 });
Check(wire == "pattern:1-2-5-8", "ключ кодируется в строку поля пароля");
Check(PatternLockCode.IsPattern(wire) && !PatternLockCode.IsPattern("2580") && !PatternLockCode.IsPattern(null),
    "pattern-строка отличается от обычного пароля");
Check(PatternLockCode.TryParse(wire, out var dots) && dots.SequenceEqual(new[] { 1, 2, 5, 8 }),
    "ключ разбирается обратно в точки 3×3");
Check(PatternLockCode.Format(wire) == "1 → 2 → 5 → 8", "человекочитаемый вид со стрелками");
Check(PatternLockCode.Format("2580") == "2580", "обычный пароль форматируется как есть");
Check(!PatternLockCode.TryParse("pattern:", out _) && !PatternLockCode.TryParse("pattern:1", out _) &&
      !PatternLockCode.TryParse("pattern:1-2-2-5", out _) && !PatternLockCode.TryParse("pattern:1-10-3-4", out _) &&
      !PatternLockCode.TryParse("pattern:a-b-c-d", out _),
    "битые ключи (пусто, одна точка, повтор, вне 1–9, не числа) отклоняются");
var roundtrip = PatternLockCode.Encode(new[] { 2, 4, 5, 6, 8, 7 });
Check(PatternLockCode.TryParse(roundtrip, out var back) && back.SequenceEqual(new[] { 2, 4, 5, 6, 8, 7 }),
    "длинный ключ переживает round-trip");

// Режим «--pdf-sample <папка>»: оставить образец отчёта для ручной проверки верстки
var sampleIndex = Array.IndexOf(args, "--pdf-sample");
if (sampleIndex >= 0 && sampleIndex + 1 < args.Length)
{
    var samplePath = Path.Combine(args[sampleIndex + 1], "Отчёт_образец.pdf");
    Directory.CreateDirectory(args[sampleIndex + 1]);
    ChecklistPdfBuilder.Build(result, finalPdf, new[] { photoPath }, Array.Empty<string>(),
        new[] { "clip_1.mov" }, fontRegular, fontBold, samplePath);
    Console.WriteLine("  ОБРАЗЕЦ: " + samplePath);
}

try { Directory.Delete(root, true); } catch { }
Console.WriteLine("\nВСЕ ПРОВЕРКИ ЧЕКЛИСТА ПРОЙДЕНЫ");
return 0;
