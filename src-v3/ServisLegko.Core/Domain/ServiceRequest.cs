namespace ServisLegko.V3.Core.Domain;

public enum RequestStatus { New, Accepted, InProgress, WaitingForParts, Ready, Completed }

public sealed record ServiceRequest(
    Guid Id,
    string CustomerName,
    string DeviceModel,
    string CustomerDescription,
    RequestStatus Status,
    DateTimeOffset CreatedAt,
    string? AccessCode = null,
    string? ManagerId = null);
