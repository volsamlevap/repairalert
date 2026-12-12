using ServisLegko.V3.Core.Domain;

namespace ServisLegko.V3.Core.Ports;

public interface IPartsCatalog
{
    Task<IReadOnlyList<PartOffer>> SearchAsync(string deviceModel, string requestedPart, CancellationToken cancellationToken);
}
