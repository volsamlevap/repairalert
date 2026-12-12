using ServisLegko.V3.Core.Domain;

namespace ServisLegko.V3.Core.Ports;

public interface IDiagnosticAnalyzer
{
    Task<IReadOnlyList<DeviceDiagnostic>> AnalyzeAsync(
        DeviceConnection device,
        IReadOnlyList<DiagnosticReport> reports,
        CancellationToken cancellationToken);
}
