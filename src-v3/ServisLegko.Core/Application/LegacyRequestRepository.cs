using System.Text.Json;
using ServisLegko.V3.Core.Domain;

namespace ServisLegko.V3.Core.Application;

/// <summary>Read-only bridge to v2.48's locally persisted request snapshots.</summary>
public sealed class LegacyRequestRepository
{
    private readonly string _directory;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public LegacyRequestRepository(string? directory = null)
    {
        _directory = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RepairAlert", "Sessions");
    }

    public IReadOnlyList<ServiceRequest> LoadMasterRequests() =>
        ReadSnapshot<MasterSnapshot, MasterJob>(_directory, "master-jobs.json")?.Jobs
            .Where(job => !string.IsNullOrWhiteSpace(job.CurrentJobId))
            .Select(job => new ServiceRequest(
                job.CurrentJobId,
                job.Client,
                job.Device,
                job.CurrentJobText,
                StatusOf(job.IsJobAccepted, job.AwaitingReport, job.ReportSaved),
                ToOffset(job.ReceivedAt),
                job.Password,
                job.UserName,
                job.Serial,
                job.Urgent,
                job.ClientId))
            .OrderByDescending(job => job.CreatedAt)
            .ToList() ?? new List<ServiceRequest>();

    public IReadOnlyList<ServiceRequest> LoadManagerRequests() =>
        ReadSnapshot<ManagerSnapshot, ManagerJob>(_directory, "manager.json")?.Jobs
            .Where(job => !string.IsNullOrWhiteSpace(job.JobId))
            .Select(job => new ServiceRequest(
                job.JobId,
                job.Client,
                job.Device,
                job.Text,
                StatusOf(job.IsAccepted, job.ReportPending, job.CompletionSaved),
                ToOffset(job.ReceivedAt),
                job.Password,
                null,
                job.Serial,
                job.Urgent))
            .OrderByDescending(job => job.CreatedAt)
            .ToList() ?? new List<ServiceRequest>();

    private static TSnapshot? ReadSnapshot<TSnapshot, TJob>(string directory, string name)
        where TSnapshot : Snapshot<TJob>
    {
        foreach (var path in new[] { Path.Combine(directory, name), Path.Combine(directory, name + ".bak") })
        {
            try
            {
                var json = File.ReadAllText(path);
                var snapshot = JsonSerializer.Deserialize<TSnapshot>(json, JsonOptions);
                if (snapshot is not null) return snapshot;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (JsonException) { }
        }
        return null;
    }

    private static DateTimeOffset? ToOffset(DateTime value) => value == default
        ? null
        : new DateTimeOffset(value.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(value, DateTimeKind.Utc)
            : value).ToLocalTime();

    private static RequestStatus StatusOf(bool accepted, bool awaitingReport, bool completed) =>
        completed ? RequestStatus.Completed : awaitingReport ? RequestStatus.Ready :
        accepted ? RequestStatus.InProgress : RequestStatus.New;

    private abstract class Snapshot<TJob>
    {
        public List<TJob> Jobs { get; set; } = new();
    }

    private sealed class MasterSnapshot : Snapshot<MasterJob> { public MasterSnapshot() { } }
    private sealed class ManagerSnapshot : Snapshot<ManagerJob> { public ManagerSnapshot() { } }

    private sealed class MasterJob
    {
        public MasterJob() { }
        public string UserName { get; set; } = "";
        public string ClientId { get; set; } = "";
        public string CurrentJobId { get; set; } = "";
        public string CurrentJobText { get; set; } = "";
        public bool IsJobAccepted { get; set; }
        public bool AwaitingReport { get; set; }
        public bool ReportSaved { get; set; }
        public DateTime ReceivedAt { get; set; }
        public string Client { get; set; } = "";
        public string Device { get; set; } = "";
        public string Serial { get; set; } = "";
        public bool Urgent { get; set; }
        public string Password { get; set; } = "";
    }

    private sealed class ManagerJob
    {
        public ManagerJob() { }
        public string JobId { get; set; } = "";
        public string Text { get; set; } = "";
        public bool IsAccepted { get; set; }
        public DateTime ReceivedAt { get; set; }
        public bool CompletionSaved { get; set; }
        public bool ReportPending { get; set; }
        public string Client { get; set; } = "";
        public string Device { get; set; } = "";
        public string Serial { get; set; } = "";
        public bool Urgent { get; set; }
        public string Password { get; set; } = "";
    }
}
