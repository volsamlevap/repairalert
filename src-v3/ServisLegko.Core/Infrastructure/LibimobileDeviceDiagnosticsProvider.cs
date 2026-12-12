using System.Diagnostics;
using System.Text;
using ServisLegko.V3.Core.Domain;
using ServisLegko.V3.Core.Ports;

namespace ServisLegko.V3.Core.Infrastructure;

/// <summary>
/// USB diagnostics adapter backed by the cross-platform libimobiledevice command-line tools.
/// The caller must package the native tools or make them available on PATH.
/// </summary>
public sealed class LibimobileDeviceDiagnosticsProvider : IIPhoneDiagnosticsProvider
{
    private const int MaximumReportBytes = 20 * 1024 * 1024;
    private const long MaximumCollectionBytes = 128L * 1024 * 1024;
    private const int MaximumReports = 500;
    private readonly string _archiveDirectory;

    public string? LastError { get; private set; }

    public LibimobileDeviceDiagnosticsProvider(string? archiveDirectory = null)
    {
        _archiveDirectory = archiveDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ServisLegko", "3.0", "Diagnostics", "Reports");
    }

    public async Task<DeviceConnection?> FindConnectedDeviceAsync(CancellationToken cancellationToken)
    {
        LastError = null;
        var list = await RunToolAsync("idevice_id", new[] { "-l" }, TimeSpan.FromSeconds(12), cancellationToken)
            .ConfigureAwait(false);
        if (list.ExitCode != 0)
        {
            LastError = ToolMessage(list, "Не удалось проверить USB-подключение iPhone.");
            return null;
        }

        foreach (var deviceId in list.StandardOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                     .Select(value => value.Trim()).Where(value => value.Length > 0))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var validation = await RunToolAsync("idevicepair", new[] { "-u", deviceId, "validate" },
                TimeSpan.FromSeconds(12), cancellationToken).ConfigureAwait(false);
            var trusted = validation.ExitCode == 0;
            var product = await RunToolAsync("ideviceinfo", new[] { "-u", deviceId, "-k", "ProductType", "-s" },
                TimeSpan.FromSeconds(12), cancellationToken).ConfigureAwait(false);
            var version = await RunToolAsync("ideviceinfo", new[] { "-u", deviceId, "-k", "ProductVersion", "-s" },
                TimeSpan.FromSeconds(12), cancellationToken).ConfigureAwait(false);

            return new DeviceConnection(deviceId,
                product.ExitCode == 0 ? product.StandardOutput.Trim() : "iPhone (модель не прочитана)",
                version.ExitCode == 0 ? version.StandardOutput.Trim() : null,
                trusted);
        }

        LastError = "iPhone не найден. Проверьте кабель, разблокируйте экран и подтвердите «Доверять этому компьютеру».";
        return null;
    }

    /// <summary>Starts the device trust flow. The user still confirms trust on the iPhone screen.</summary>
    public async Task<bool> PairDeviceAsync(string deviceId, CancellationToken cancellationToken)
    {
        LastError = null;
        var result = await RunToolAsync("idevicepair", new[] { "-u", deviceId, "pair" },
            TimeSpan.FromMinutes(2), cancellationToken).ConfigureAwait(false);
        if (result.ExitCode == 0) return true;
        LastError = ToolMessage(result, "Не удалось сопрячь iPhone.");
        return false;
    }

    public async Task<IReadOnlyList<DiagnosticReport>> CollectReportsAsync(
        DeviceConnection device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (!device.IsTrusted)
            throw new InvalidOperationException("Сначала разблокируйте iPhone и подтвердите доверие к этому компьютеру.");

        var safeId = string.Concat(device.DeviceId.Select(character =>
            char.IsAsciiLetterOrDigit(character) || character is '-' or '_' ? character : '_'));
        var sessionDirectory = Path.Combine(_archiveDirectory, safeId,
            DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss-fff"));
        Directory.CreateDirectory(sessionDirectory);

        // -k copies reports to the local archive without removing them from the phone.
        var transfer = await RunToolAsync("idevicecrashreport",
            new[] { "-k", "-u", device.DeviceId, sessionDirectory }, TimeSpan.FromMinutes(3), cancellationToken)
            .ConfigureAwait(false);
        if (transfer.ExitCode != 0)
            throw new IOException(ToolMessage(transfer, "Не удалось получить crash-репорты с iPhone."));

        var reports = new List<DiagnosticReport>();
        long totalBytes = 0;
        foreach (var path in Directory.EnumerateFiles(sessionDirectory, "*", SearchOption.AllDirectories)
                     .Where(IsSupportedReport).OrderBy(File.GetLastWriteTimeUtc))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var info = new FileInfo(path);
            if (info.Length > MaximumReportBytes) continue;
            if (reports.Count >= MaximumReports || totalBytes + info.Length > MaximumCollectionBytes) break;
            var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            totalBytes += bytes.LongLength;
            reports.Add(new DiagnosticReport(Path.GetFileName(path), info.Extension.TrimStart('.').ToLowerInvariant(),
                bytes, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero)));
        }
        return reports;
    }

    private static bool IsSupportedReport(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".ips" or ".crash" or ".panic" or ".plist";

    private async Task<ToolResult> RunToolAsync(string tool, IReadOnlyList<string> arguments,
        TimeSpan timeout, CancellationToken cancellationToken)
    {
        var executable = ResolveTool(tool);
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start()) throw new IOException("Не удалось запустить " + tool + ".");
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            throw new FileNotFoundException(
                $"Не найдена утилита {tool}. Установите libimobiledevice либо положите её в папку tools приложения.",
                executable, exception);
        }

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        var stdout = process.StandardOutput.ReadToEndAsync(timeoutSource.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeoutSource.Token);
        try { await process.WaitForExitAsync(timeoutSource.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            if (cancellationToken.IsCancellationRequested) throw;
            throw new TimeoutException($"Утилита {tool} не ответила за {timeout.TotalSeconds:0} секунд.");
        }
        return new ToolResult(process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
    }

    private static string ResolveTool(string name)
    {
        var executableName = OperatingSystem.IsWindows() ? name + ".exe" : name;
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "tools", "libimobiledevice", executableName),
            Path.Combine(AppContext.BaseDirectory, "tools", executableName)
        };
        if (OperatingSystem.IsMacOS())
        {
            candidates.Add(Path.Combine("/opt/homebrew/bin", executableName));
            candidates.Add(Path.Combine("/usr/local/bin", executableName));
        }
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            if (!string.IsNullOrWhiteSpace(directory)) candidates.Add(Path.Combine(directory, executableName));
        return candidates.FirstOrDefault(File.Exists) ?? executableName;
    }

    private static string ToolMessage(ToolResult result, string fallback)
    {
        var detail = string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardOutput : result.StandardError;
        return string.IsNullOrWhiteSpace(detail) ? fallback : fallback + " " + detail.Trim();
    }

    private sealed record ToolResult(int ExitCode, string StandardOutput, string StandardError);
}
