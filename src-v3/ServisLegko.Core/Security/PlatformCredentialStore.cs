using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ServisLegko.V3.Core.Security;

/// <summary>Small OS-backed credential store for the supported desktop platforms.</summary>
public sealed class PlatformCredentialStore
{
    private const string MacService = "ServisLegko.3.0";

    public byte[]? Read(string key) => OperatingSystem.IsWindows()
        ? ReadWindows(key)
        : OperatingSystem.IsMacOS() ? ReadMac(key) : null;

    public void Write(string key, byte[] secret)
    {
        if (OperatingSystem.IsWindows()) { WriteWindows(key, secret); return; }
        if (OperatingSystem.IsMacOS()) { WriteMac(key, secret); return; }
        throw new PlatformNotSupportedException("Хранилище секретов 3.0 поддерживается на Windows и macOS.");
    }

    public void Delete(string key)
    {
        if (OperatingSystem.IsWindows()) { CredDelete(key, 1, 0); return; }
        if (OperatingSystem.IsMacOS()) { RunMacSecurity("delete-generic-password", new[] { "-s", MacService, "-a", key }, allowFailure: true); return; }
        throw new PlatformNotSupportedException("Хранилище секретов 3.0 поддерживается на Windows и macOS.");
    }

    private static byte[]? ReadWindows(string key)
    {
        if (!CredRead(key, 1, 0, out var pointer)) return null;
        try
        {
            var credential = Marshal.PtrToStructure<NativeCredential>(pointer);
            if (credential.CredentialBlob == IntPtr.Zero || credential.CredentialBlobSize == 0) return null;
            var result = new byte[credential.CredentialBlobSize];
            Marshal.Copy(credential.CredentialBlob, result, 0, result.Length);
            return result;
        }
        finally { CredFree(pointer); }
    }

    private static void WriteWindows(string key, byte[] secret)
    {
        var blob = Marshal.AllocHGlobal(secret.Length);
        var target = Marshal.StringToHGlobalUni(key);
        var username = Marshal.StringToHGlobalUni(Environment.UserName);
        try
        {
            Marshal.Copy(secret, 0, blob, secret.Length);
            var credential = new NativeCredential
            {
                Type = 1,
                TargetName = target,
                CredentialBlobSize = (uint)secret.Length,
                CredentialBlob = blob,
                Persist = 2,
                UserName = username
            };
            if (!CredWrite(ref credential, 0))
                throw new InvalidOperationException("Не удалось сохранить ключ в Windows Credential Manager. Код: " + Marshal.GetLastWin32Error());
        }
        finally
        {
            Marshal.FreeHGlobal(blob);
            Marshal.FreeHGlobal(target);
            Marshal.FreeHGlobal(username);
        }
    }

    private static byte[]? ReadMac(string key)
    {
        var result = RunMacSecurity("find-generic-password", new[] { "-s", MacService, "-a", key, "-w" }, allowFailure: true);
        if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.Output)) return null;
        try { return Convert.FromBase64String(result.Output.Trim()); }
        catch (FormatException) { return null; }
    }

    private static void WriteMac(string key, byte[] secret)
    {
        var encoded = Convert.ToBase64String(secret);
        var result = RunMacSecurity("add-generic-password", new[] { "-U", "-s", MacService, "-a", key, "-w", encoded }, allowFailure: true);
        if (result.ExitCode != 0)
            throw new InvalidOperationException("Не удалось сохранить ключ в macOS Keychain: " + result.Output.Trim());
    }

    private static (int ExitCode, string Output) RunMacSecurity(string command, string[] arguments, bool allowFailure = false)
    {
        var start = new ProcessStartInfo("/usr/bin/security") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        start.ArgumentList.Add(command);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить macOS Keychain utility.");
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        var output = outputTask.GetAwaiter().GetResult();
        var error = errorTask.GetAwaiter().GetResult();
        var combined = string.IsNullOrWhiteSpace(error) ? output : error;
        if (!allowFailure && process.ExitCode != 0)
            throw new InvalidOperationException("Ошибка macOS Keychain: " + combined.Trim());
        return (process.ExitCode, combined);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public NativeFileTime LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeFileTime { public uint Low; public uint High; }

    [DllImport("Advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("Advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWrite(ref NativeCredential credential, uint flags);

    [DllImport("Advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("Advapi32.dll", EntryPoint = "CredFree")]
    private static extern void CredFree(IntPtr credential);
}
