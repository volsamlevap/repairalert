using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ServisLegko.V3.Core.Network;

public sealed class NetworkProfile
{
    [JsonIgnore]
    public string ClientId { get; set; } = Guid.NewGuid().ToString("N");
    public string MasterAddress { get; set; } = "";
    [JsonIgnore]
    public string PairSecret { get; set; } = "";
}

/// <summary>Persists only the master address; credentials stay in memory until OS credential stores are added.</summary>
public sealed class NetworkProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };
    private readonly string _profilePath;
    private readonly string _legacyPath;

    public NetworkProfileStore(string? directory = null)
    {
        var baseDirectory = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ServisLegko", "3.0");
        _profilePath = Path.Combine(baseDirectory, "network-profile.json");
        _legacyPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RepairAlert", "settings.json");
    }

    public NetworkProfile Load()
    {
        var profile = TryRead(_profilePath);
        if (profile is not null) return profile;

        var legacy = TryRead(_legacyPath);
        profile = new NetworkProfile();
        if (legacy is not null)
        {
            profile.MasterAddress = legacy.MasterAddress;
        }
        Save(profile);
        return profile;
    }

    public void Save(NetworkProfile profile)
    {
        var directory = Path.GetDirectoryName(_profilePath)!;
        Directory.CreateDirectory(directory);
        var temporary = _profilePath + ".tmp-" + Guid.NewGuid().ToString("N");
        var backup = _profilePath + ".bak";
        var bytes = new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(profile, JsonOptions));
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(true);
        }
        try
        {
            if (File.Exists(_profilePath))
            {
                try { File.Replace(temporary, _profilePath, backup, true); return; }
                catch (PlatformNotSupportedException) { }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            File.Move(temporary, _profilePath, true);
        }
        catch
        {
            try { File.Delete(temporary); } catch { }
            throw;
        }
    }

    private static NetworkProfile? TryRead(string path)
    {
        foreach (var candidate in new[] { path, path + ".bak" })
        {
            try
            {
                if (!File.Exists(candidate)) continue;
                return JsonSerializer.Deserialize<NetworkProfile>(File.ReadAllText(candidate), JsonOptions);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (JsonException) { }
        }
        return null;
    }
}
