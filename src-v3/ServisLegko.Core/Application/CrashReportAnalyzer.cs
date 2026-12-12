using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ServisLegko.V3.Core.Domain;
using ServisLegko.V3.Core.Ports;

namespace ServisLegko.V3.Core.Application;

/// <summary>
/// Conservative local analyzer for common Apple .ips and legacy .crash reports.
/// It identifies report classes and extracts evidence; it does not claim a hardware diagnosis.
/// </summary>
public sealed class CrashReportAnalyzer : IDiagnosticAnalyzer
{
    private const int MaximumReportBytes = 20 * 1024 * 1024;
    private static readonly Regex TextField = new("^(?<key>[^:]+):\\s*(?<value>.*)$", RegexOptions.Compiled);

    public Task<IReadOnlyList<DeviceDiagnostic>> AnalyzeAsync(
        DeviceConnection device,
        IReadOnlyList<DiagnosticReport> reports,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(reports);
        var findings = new List<DeviceDiagnostic>(reports.Count);
        foreach (var report in reports)
        {
            cancellationToken.ThrowIfCancellationRequested();
            findings.Add(AnalyzeReport(device, report));
        }
        return Task.FromResult<IReadOnlyList<DeviceDiagnostic>>(findings);
    }

    private static DeviceDiagnostic AnalyzeReport(DeviceConnection device, DiagnosticReport report)
    {
        var name = Path.GetFileName(report.FileName);
        var text = report.Content.Length <= MaximumReportBytes
            ? Encoding.UTF8.GetString(report.Content.Span)
            : "";
        var root = TryParseReportJson(text);
        var fields = ParseTextFields(text);
        var panic = ReadJsonString(root, "panicString") ?? FindTextValue(fields, "panicString");
        var process = ReadJsonString(root, "procName") ?? FindTextValue(fields, "Process") ?? FindTextValue(fields, "Process Name");
        var bundle = ReadJsonString(root, "CFBundleIdentifier") ?? ReadJsonString(root, "bundleID") ?? FindTextValue(fields, "Identifier");
        var exceptionType = ReadNestedJsonString(root, "exception", "type") ?? FindTextValue(fields, "Exception Type");
        var exceptionSubtype = ReadNestedJsonString(root, "exception", "subtype") ?? FindTextValue(fields, "Exception Subtype");
        var exceptionCodes = ReadNestedJsonString(root, "exception", "codes") ?? FindTextValue(fields, "Exception Codes");
        var exceptionNote = ReadJsonString(root, "exceptionNote") ?? FindTextValue(fields, "Exception Note");
        var terminationNamespace = ReadNestedJsonString(root, "termination", "namespace");
        var terminationCode = ReadNestedJsonCode(root, "termination", "code");
        var terminationDescription = ReadJsonString(root, "terminationDescription") ?? FindTextValue(fields, "Termination Description");
        var termination = BuildTermination(terminationNamespace, terminationCode) ?? FindTextValue(fields, "Termination Reason");
        var incident = ReadJsonString(root, "incident") ?? FindTextValue(fields, "Incident Identifier");
        var dateText = ReadJsonString(root, "captureTime") ?? ReadJsonString(root, "timestamp") ?? FindTextValue(fields, "Date/Time");
        DateTimeOffset? occurredAt = DateTimeOffset.TryParse(dateText, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsedDate) ? parsedDate : report.ModifiedAt;

        var lowerName = name.ToLowerInvariant();
        var kind = Classify(lowerName, panic, exceptionType, termination, root);
        var evidence = new List<string> { "Файл: " + name };
        AddEvidence(evidence, "Процесс", process);
        AddEvidence(evidence, "Bundle ID", bundle);
        AddEvidence(evidence, "Тип исключения", exceptionType);
        AddEvidence(evidence, "Подтип исключения", exceptionSubtype);
        AddEvidence(evidence, "Коды исключения", exceptionCodes);
        AddEvidence(evidence, "Примечание исключения", exceptionNote);
        AddEvidence(evidence, "Причина завершения", termination);
        AddEvidence(evidence, "Описание завершения", terminationDescription);
        AddEvidence(evidence, "Крупнейший потребитель памяти (не обязательно завершённый процесс)", ReadJsonString(root, "largestProcess"));
        AddEvidence(evidence, "Паника ядра", panic);
        AddEvidence(evidence, "Incident ID", incident);
        if (text.Length > MaximumReportBytes) evidence.Add("Файл больше лимита анализа 20 МБ; содержимое не разбиралось.");

        var (summary, checks, confidence) = Recommendation(kind, process, panic, termination,
            terminationDescription, exceptionType, exceptionSubtype, incident);
        return new DeviceDiagnostic(
            string.IsNullOrWhiteSpace(incident) ? name : incident,
            device.ProductType,
            device.OsVersion ?? "",
            occurredAt,
            kind,
            summary,
            null,
            confidence,
            evidence,
            checks);
    }

    private static DiagnosticReportKind Classify(string name, string? panic, string? exception,
        string? termination, JsonElement? root)
    {
        if (name.Contains("panic-full", StringComparison.Ordinal) || name.Contains("panic-base", StringComparison.Ordinal) ||
            !string.IsNullOrWhiteSpace(panic)) return DiagnosticReportKind.Panic;
        if (name.Contains("jetsam", StringComparison.Ordinal) || !string.IsNullOrWhiteSpace(ReadJsonString(root, "largestProcess")) ||
            ReadJsonString(root, "memoryStatus") is not null) return DiagnosticReportKind.Jetsam;
        if (name.Contains("thermal", StringComparison.Ordinal) || name.Contains("thermald", StringComparison.Ordinal))
            return DiagnosticReportKind.Thermal;
        if (!string.IsNullOrWhiteSpace(exception) || !string.IsNullOrWhiteSpace(termination) ||
            name.EndsWith(".crash", StringComparison.OrdinalIgnoreCase)) return DiagnosticReportKind.AppCrash;
        if (name.Contains("resetcounter", StringComparison.Ordinal) || name.Contains("analytics", StringComparison.Ordinal))
            return DiagnosticReportKind.Analytics;
        return DiagnosticReportKind.Unknown;
    }

    private static (string Summary, IReadOnlyList<string> Checks, FindingConfidence Confidence) Recommendation(
        DiagnosticReportKind kind, string? process, string? panic, string? termination,
        string? terminationDescription, string? exceptionType, string? exceptionSubtype, string? incident)
    {
        if (kind == DiagnosticReportKind.AppCrash && IsWatchdogTermination(termination, terminationDescription))
            return (
                $"Процесс {Empty(process)} завершён watchdog из-за долгого отсутствия отклика. Это системное завершение процесса, а не признак неисправности детали.",
                new[] { "Посмотрите Termination Description и время до завершения.", "Проверьте, не блокировался ли главный поток длительной операцией.", "Сопоставьте событие с жалобой клиента и повторяемостью." },
                FindingConfidence.High);

        if (kind == DiagnosticReportKind.AppCrash && string.Equals(exceptionType, "EXC_RESOURCE", StringComparison.OrdinalIgnoreCase))
        {
            var resource = ResourceTitle(exceptionSubtype);
            return (
                $"Процесс {Empty(process)} превысил системный лимит ресурса{(resource is null ? "" : ": " + resource)}. Это не доказывает аппаратную неисправность.",
                new[] { "Сверьте Exception Subtype и Exception Message с нагрузкой устройства.", "Проверьте повторяемость и процесс, указанный в отчёте.", "Если есть жалоба на перезагрузку всего устройства, ищите отдельные panic/ResetCounter отчёты." },
                FindingConfidence.High);
        }

        return kind switch
        {
            DiagnosticReportKind.Panic => (
                "Обнаружен отчёт kernel panic. Он подтверждает аварийный перезапуск, но сам по себе не указывает надёжно на конкретную неисправную деталь.",
                new[] { "Сверьте время отчёта с жалобой клиента и повторяемостью перезапусков.", "Сохраните полный panic-отчёт и проверьте устройство штатной диагностикой.", "Перед выводом о плате, датчике или шлейфе сопоставьте panicString с другими отчётами и результатами осмотра." },
                string.IsNullOrWhiteSpace(panic) ? FindingConfidence.Medium : FindingConfidence.High),
            DiagnosticReportKind.Jetsam => (
                "Обнаружен Jetsam-отчёт о давлении на память. Указанный в нём крупнейший потребитель памяти не обязательно является завершённым процессом или причиной проблемы.",
                new[] { "Сопоставьте время Jetsam с жалобой и нагрузкой приложений.", "Изучите список процессов и признаки завершения в самом отчёте; не считайте largestProcess виновником автоматически.", "Если перезапускается всё устройство, ищите отдельный panic или ResetCounter отчёт." },
                FindingConfidence.High),
            DiagnosticReportKind.Thermal => (
                "Найден тепловой отчёт. Он может отражать перегрев или защитное ограничение производительности; причина требует проверки условий и датчиков.",
                new[] { "Уточните, нагревалось ли устройство, было ли оно на зарядке или под высокой нагрузкой.", "Проверьте температуру, состояние аккумулятора и датчики при штатной диагностике.", "Не назначайте замену детали только по одному thermal-отчёту." },
                FindingConfidence.Medium),
            DiagnosticReportKind.AppCrash => (
                string.IsNullOrWhiteSpace(process) ? "Обнаружен отчёт о сбое процесса." : $"Обнаружен сбой процесса: {process}.",
                new[] { "Проверьте exception/termination и повторяемость сбоя.", "Если падает одно приложение, сначала исключите его данные, версию и нагрузку.", "Аппаратную причину рассматривайте только при подтверждении другими тестами." },
                string.IsNullOrWhiteSpace(termination) ? FindingConfidence.Medium : FindingConfidence.High),
            DiagnosticReportKind.Analytics => (
                "Найден аналитический отчёт, но по его типу нельзя надёжно определить причину неисправности.",
                new[] { "Сопоставьте отчёт с временем обращения и симптомами.", "Ищите рядом относящиеся к тому же событию panic, Jetsam или crash-отчёты." },
                FindingConfidence.Low),
            _ => (
                "Формат отчёта пока не распознан. Содержимое сохранено для ручного разбора.",
                new[] { "Проверьте имя и формат исходного файла.", "Сопоставьте время файла с жалобой клиента.", "Не делайте вывод о неисправном узле без подтверждающих данных." },
                FindingConfidence.Low)
        };
    }

    private static bool IsWatchdogTermination(string? reason, string? description) =>
        (reason?.Contains("8badf00d", StringComparison.OrdinalIgnoreCase) ?? false) ||
        (description?.Contains("watchdog", StringComparison.OrdinalIgnoreCase) ?? false);

    private static string? ResourceTitle(string? subtype)
    {
        if (string.IsNullOrWhiteSpace(subtype)) return null;
        if (subtype.Contains("CPU", StringComparison.OrdinalIgnoreCase)) return "CPU";
        if (subtype.Contains("MEMORY", StringComparison.OrdinalIgnoreCase)) return "память";
        if (subtype.Contains("WAKEUPS", StringComparison.OrdinalIgnoreCase)) return "частота пробуждений";
        if (subtype.Contains("IO", StringComparison.OrdinalIgnoreCase)) return "дисковые операции";
        return subtype;
    }

    private static string Empty(string? value) => string.IsNullOrWhiteSpace(value) ? "процесс" : value;

    private static string? ReadNestedJsonString(JsonElement? root, string objectName, string propertyName)
    {
        if (root is not { ValueKind: JsonValueKind.Object } element ||
            !TryFindProperty(element, objectName, out var nested) || nested.ValueKind != JsonValueKind.Object ||
            !TryFindProperty(nested, propertyName, out var value)) return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
    }

    private static string? ReadNestedJsonCode(JsonElement? root, string objectName, string propertyName)
    {
        if (root is not { ValueKind: JsonValueKind.Object } element ||
            !TryFindProperty(element, objectName, out var nested) || nested.ValueKind != JsonValueKind.Object ||
            !TryFindProperty(nested, propertyName, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetUInt64(out var number))
            return $"0x{number:x} ({number})";
        return value.ToString();
    }

    private static string? BuildTermination(string? terminationNamespace, string? terminationCode)
    {
        if (string.IsNullOrWhiteSpace(terminationNamespace) && string.IsNullOrWhiteSpace(terminationCode)) return null;
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(terminationNamespace)) parts.Add("Namespace " + terminationNamespace);
        if (!string.IsNullOrWhiteSpace(terminationCode)) parts.Add("Code " + terminationCode);
        return string.Join(", ", parts);
    }

    private static JsonElement? TryParseReportJson(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return JsonDocument.Parse(text).RootElement.Clone(); }
        catch (JsonException) { }
        // Some .ips exports contain a metadata JSON object followed by the report JSON object.
        JsonElement? best = null;
        var bestScore = 0;
        foreach (var line in text.Split('\n'))
        {
            var candidate = line.Trim();
            if (!candidate.StartsWith('{')) continue;
            try
            {
                using var document = JsonDocument.Parse(candidate);
                var root = document.RootElement.Clone();
                var score = new[] { "bug_type", "procName", "panicString", "exception", "termination", "threads", "memoryStatus" }
                    .Count(key => TryFindProperty(root, key, out _));
                if (score > bestScore) { best = root; bestScore = score; }
            }
            catch (JsonException) { }
        }
        return best;
    }

    private static string? ReadJsonString(JsonElement? root, string propertyName)
    {
        if (root is not { ValueKind: JsonValueKind.Object } element) return null;
        if (TryFindProperty(element, propertyName, out var value))
        {
            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Object or JsonValueKind.Array => value.GetRawText(),
                _ => value.ToString()
            };
        }
        return null;
    }

    private static bool TryFindProperty(JsonElement element, string propertyName, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase))
                { value = property.Value; return true; }
                if (TryFindProperty(property.Value, propertyName, out value)) return true;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                if (TryFindProperty(item, propertyName, out value)) return true;
        }
        value = default;
        return false;
    }

    private static Dictionary<string, string> ParseTextFields(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split('\n'))
        {
            var match = TextField.Match(line.Trim());
            if (match.Success) result[match.Groups["key"].Value.Trim()] = match.Groups["value"].Value.Trim();
        }
        return result;
    }

    private static string? FindTextValue(IReadOnlyDictionary<string, string> fields, string key) =>
        fields.TryGetValue(key, out var value) ? value : null;

    private static void AddEvidence(List<string> evidence, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) evidence.Add(label + ": " + value.Trim());
    }
}
