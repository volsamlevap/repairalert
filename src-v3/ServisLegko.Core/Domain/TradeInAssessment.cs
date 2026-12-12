namespace ServisLegko.V3.Core.Domain;

public enum DeviceCheck { Pass, Defect, NotChecked }

public sealed record TradeInAssessment(
    Guid Id,
    string Model,
    string Storage,
    string Color,
    int? BatteryHealthPercent,
    string? SerialOrImei,
    IReadOnlyDictionary<string, DeviceCheck> Checks,
    IReadOnlyList<string> Defects,
    decimal? BuyoutOffer,
    string Currency,
    IReadOnlyList<string> PhotoPaths,
    DateTimeOffset AssessedAt);
