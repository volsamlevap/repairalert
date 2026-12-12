using ServisLegko.V3.Core.Domain;

namespace ServisLegko.V3.Core.Ports;

public interface IIPhoneDiagnosticsProvider
{
    Task<DeviceConnection?> FindConnectedDeviceAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<DiagnosticReport>> CollectReportsAsync(DeviceConnection device, CancellationToken cancellationToken);
}

public sealed record DeviceConnection(string DeviceId, string ProductType, string? OsVersion, bool IsTrusted);
public sealed record DiagnosticReport(string FileName, string Format, ReadOnlyMemory<byte> Content, DateTimeOffset? ModifiedAt);
