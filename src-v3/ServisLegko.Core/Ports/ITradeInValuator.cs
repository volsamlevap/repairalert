using ServisLegko.V3.Core.Domain;

namespace ServisLegko.V3.Core.Ports;

public interface ITradeInValuator
{
    Task<decimal?> EstimateAsync(TradeInAssessment assessment, CancellationToken cancellationToken);
}
