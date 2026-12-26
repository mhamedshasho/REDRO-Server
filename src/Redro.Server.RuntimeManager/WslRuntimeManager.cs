using System.Diagnostics;
using Microsoft.Extensions.Options;

namespace Redro.Server.RuntimeManager;

public enum RuntimeState
{
    Ready,
    DistributionNotInstalled,
    WslUnavailable,
    ProbeFailed
}

public sealed record RuntimeProbeResult(
    RuntimeState State,
    string Detail,
    DateTimeOffset CheckedAtUtc);

public sealed class WslRuntimeManager(
    ILogger<WslRuntimeManager> logger,
    IOptions<RuntimeManagerOptions> options)
{
    private readonly RuntimeManagerOptions _options = options.Value;
    private readonly string _wslPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.System),
        "wsl.exe");

    public async Task<RuntimeProbeResult> ProbeAsync(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Result(RuntimeState.WslUnavailable, "Runtime Manager requires Windows.");
        }

        if (!File.Exists(_wslPath))
        {
            return Result(RuntimeState.WslUnavailable, "wsl.exe was not found in the Windows system directory.");
        }

        try
        {
            ProcessResult list = await RunWslAsync(
                ["--list", "--quiet"],
                cancellationToken);

            if (list.ExitCode != 0)
            {
                logger.LogWarning("WSL distribution enumeration failed with exit code {ExitCode}.", list.ExitCode);
                return Result(RuntimeState.ProbeFailed, "WSL could not enumerate registered distributions.");
            }

            // WSL --list output may contain UTF-16 NUL characters even when
            // Process redirects standard output. Normalize before comparing.
            string[] distributions = list.StandardOutput
                .Replace("\0", string.Empty, StringComparison.Ordinal)
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            bool registered = distributions.Any(name =>
                string.Equals(name.TrimStart('*', ' '), _options.DistributionName, StringComparison.OrdinalIgnoreCase));

            if (!registered)
            {
                return Result(
                    RuntimeState.DistributionNotInstalled,
                    $"The managed distribution '{_options.DistributionName}' is not registered for this service identity.");
            }

            // This executes a fixed, non-interactive probe. No customer input
            // is passed to a shell and no arbitrary command execution is exposed.
            ProcessResult probe = await RunWslAsync(
                ["--distribution", _options.DistributionName, "--exec", "/usr/bin/true"],
                cancellationToken);

            if (probe.ExitCode != 0)
            {
                logger.LogWarning("Managed WSL distribution probe failed with exit code {ExitCode}.", probe.ExitCode);
                return Result(RuntimeState.ProbeFailed, "The managed distribution is registered but did not pass its readiness probe.");
            }

            return Result(RuntimeState.Ready, "The managed WSL distribution is responding.");
        }
        catch (FileNotFoundException)
        {
            return Result(RuntimeState.WslUnavailable, "wsl.exe could not be started.");
        }
        catch (TimeoutException)
        {
            return Result(RuntimeState.ProbeFailed, "The WSL readiness probe exceeded its configured timeout.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Result(RuntimeState.ProbeFailed, "The WSL readiness probe was cancelled after its timeout.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Unexpected error while probing the managed WSL runtime.");
            return Result(RuntimeState.ProbeFailed, "An unexpected error occurred while checking WSL.");
        }
    }

    private async Task<ProcessResult> RunWslAsync(
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = _wslPath,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            },
            EnableRaisingEvents = true
        };

        foreach (string argument in arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        if (!process.Start())
        {
            throw new InvalidOperationException("Windows could not start wsl.exe.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.CommandTimeoutSeconds, 5, 120)));

        Task<string> stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        Task<string> stderr = process.StandardError.ReadToEndAsync(timeout.Token);

        try
        {
            await process.WaitForExitAsync(timeout.Token);
            return new ProcessResult(
                process.ExitCode,
                await stdout,
                await stderr);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
                // The process exited between the state check and Kill.
            }

            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new TimeoutException("The WSL command exceeded its configured timeout.");
        }
    }

    private static RuntimeProbeResult Result(RuntimeState state, string detail) =>
        new(state, detail, DateTimeOffset.UtcNow);

    private sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);
}
