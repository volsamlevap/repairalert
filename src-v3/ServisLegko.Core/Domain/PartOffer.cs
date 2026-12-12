namespace ServisLegko.V3.Core.Domain;

public enum StockState { InStock, OnOrder, OutOfStock, Unknown }

public sealed record PartOffer(
    string ProductId,
    string Name,
    string DeviceModel,
    decimal? Price,
    string Currency,
    StockState Stock,
    DateTimeOffset CheckedAt,
    Uri? ProductUrl);
