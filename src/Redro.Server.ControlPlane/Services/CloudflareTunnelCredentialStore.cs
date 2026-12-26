using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Security.Cryptography;
using System.Text;

namespace Redro.Server.ControlPlane.Services;

/// <summary>
/// Stores the customer-owned Cloudflare Tunnel token encrypted with Windows DPAPI
/// machine scope. The installer must apply restrictive ACLs to the containing
/// ProgramData directory for the REDRO service identity and local Administrators.
/// </summary>
public sealed class CloudflareTunnelCredentialStore
{
    private const int CryptProtectLocalMachine = 0x4;
    private readonly string _credentialPath;

    public CloudflareTunnelCredentialStore()
    {
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (string.IsNullOrWhiteSpace(programData))
        {
            throw new InvalidOperationException("The Windows ProgramData directory is unavailable.");
        }

        _credentialPath = Path.Combine(programData, "REDRO", "Server", "Cloudflare", "tunnel-token.dpapi");
    }

    public bool IsConfigured => File.Exists(_credentialPath);

    public async Task SaveAsync(string token, CancellationToken cancellationToken = default)
    {
        EnsureWindows();
        var plaintext = Encoding.UTF8.GetBytes(token);
        var protectedBytes = Protect(plaintext);
        CryptographicOperations.ZeroMemory(plaintext);

        var directory = Path.GetDirectoryName(_credentialPath)!;
        Directory.CreateDirectory(directory);
        await RestrictDirectoryAccessAsync(directory, cancellationToken);
        var temporaryPath = _credentialPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporaryPath, protectedBytes, cancellationToken);
            File.Move(temporaryPath, _credentialPath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedBytes);
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    public async Task<string?> ReadAsync(CancellationToken cancellationToken = default)
    {
        EnsureWindows();
        if (!File.Exists(_credentialPath))
        {
            return null;
        }

        var protectedBytes = await File.ReadAllBytesAsync(_credentialPath, cancellationToken);
        var plaintext = Unprotect(protectedBytes);
        try
        {
            return Encoding.UTF8.GetString(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedBytes);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public Task DeleteAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureWindows();
        if (File.Exists(_credentialPath))
        {
            File.Delete(_credentialPath);
        }

        return Task.CompletedTask;
    }

    private static async Task RestrictDirectoryAccessAsync(string directory, CancellationToken cancellationToken)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User?.Value;
        if (string.IsNullOrWhiteSpace(sid))
        {
            throw new UnauthorizedAccessException("The REDRO process identity could not be resolved for credential ACL setup.");
        }

        var startInfo = new ProcessStartInfo("icacls.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        startInfo.ArgumentList.Add(directory);
        startInfo.ArgumentList.Add("/inheritance:r");
        startInfo.ArgumentList.Add("/grant:r");
        startInfo.ArgumentList.Add("*S-1-5-18:(OI)(CI)F");
        startInfo.ArgumentList.Add("*S-1-5-32-544:(OI)(CI)F");
        startInfo.ArgumentList.Add($"*{sid}:(OI)(CI)F");
        startInfo.ArgumentList.Add("/T");
        startInfo.ArgumentList.Add("/C");

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start Windows ACL configuration.");
        var standardErrorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        var standardError = await standardErrorTask;
        if (process.ExitCode != 0)
        {
            throw new UnauthorizedAccessException("Could not restrict Cloudflare credential directory permissions: " + standardError);
        }
    }

    private static void EnsureWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Cloudflare Tunnel credentials are supported on Windows hosts only.");
        }
    }

    private static byte[] Protect(byte[] value) => Transform(value, protect: true);
    private static byte[] Unprotect(byte[] value) => Transform(value, protect: false);

    private static byte[] Transform(byte[] value, bool protect)
    {
        var inputPointer = Marshal.AllocHGlobal(value.Length);
        try
        {
            Marshal.Copy(value, 0, inputPointer, value.Length);
            var input = new DataBlob { Length = value.Length, Data = inputPointer };
            DataBlob output;
            var succeeded = protect
                ? CryptProtectData(ref input, "REDRO Cloudflare Tunnel Token", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectLocalMachine, out output)
                : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out output);

            if (!succeeded)
            {
                throw new CryptographicException(Marshal.GetLastWin32Error());
            }

            try
            {
                var result = new byte[output.Length];
                Marshal.Copy(output.Data, result, 0, output.Length);
                return result;
            }
            finally
            {
                Marshal.Copy(new byte[output.Length], 0, output.Data, output.Length);
                LocalFree(output.Data);
            }
        }
        finally
        {
            Marshal.Copy(new byte[value.Length], 0, inputPointer, value.Length);
            Marshal.FreeHGlobal(inputPointer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Length;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob dataIn,
        string description,
        IntPtr optionalEntropy,
        IntPtr reserved,
        IntPtr prompt,
        int flags,
        out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob dataIn,
        IntPtr description,
        IntPtr optionalEntropy,
        IntPtr reserved,
        IntPtr prompt,
        int flags,
        out DataBlob dataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
