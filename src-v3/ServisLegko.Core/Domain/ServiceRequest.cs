namespace ServisLegko.V3.Core.Domain;

public enum RequestStatus { New, Accepted, InProgress, WaitingForParts, Ready, Completed }

public sealed record ServiceRequest(
    string Id,
    string CustomerName,
    string DeviceModel,
    string CustomerDescription,
    RequestStatus Status,
    DateTimeOffset? CreatedAt,
    string? AccessCode = null,
    string? AssignedTo = null,
    string? SerialOrImei = null,
    bool Urgent = false,
    string? RemotePeerId = null);
