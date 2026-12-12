namespace ServisLegko.V3.Core.Domain;

public enum DiagnosticReportKind { AppCrash, Panic, Jetsam, Thermal, Analytics, Unknown }
public enum FindingConfidence { Low, Medium, High }

public sealed record DeviceDiagnostic(
    string ReportId,
    string DeviceModel,
    string OperatingSystem,
    DateTimeOffset? OccurredAt,
    DiagnosticReportKind Kind,
    string Summary,
    string? SuspectedSubsystem,
    FindingConfidence Confidence,
    IReadOnlyList<string> Evidence,
    IReadOnlyList<string> SuggestedChecks);
