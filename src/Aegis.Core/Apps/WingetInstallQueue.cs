using System.Diagnostics;
using System.Threading;
using Aegis.Core.Execution;
using Aegis.Core.Models;

namespace Aegis.Core.Apps;

public sealed record AppPackageResult(string AppId, bool Succeeded, string? Error);

public sealed record AppPackageProgress(
    int Completed,
    int Total,
    string CurrentApp,
    bool Succeeded,
    string Message);

public sealed class WingetInstallQueue
{
    public async Task UpgradeAllAsync(
        IProgress<ExecutionLogEntry>? progress = null,
        CancellationToken cancellationToken = default)
    {
        const string executable = "winget.exe";
        var arguments = new[]
        {
            "upgrade", "--all", "--silent", "--accept-package-agreements",
            "--accept-source-agreements", "--disable-interactivity"
        };
        var startInfo = CreateStartInfo(executable, arguments);
        progress?.Report(new ExecutionLogEntry(
            DateTimeOffset.Now,
            ExecutionLogLevel.Command,
            $"{executable} {string.Join(' ', arguments)}"));

        using var process = new Process { StartInfo = startInfo };
        var started = false;
        try
        {
            if (!process.Start())
            {
                throw new InvalidOperationException("winget.exe could not be started.");
            }

            started = true;
            var stdout = PumpLinesAsync(process.StandardOutput, "Winget upgrade", progress, cancellationToken);
            var stderr = PumpLinesAsync(process.StandardError, "Winget upgrade", progress, cancellationToken);
            await Task.WhenAll(
                process.WaitForExitAsync(cancellationToken),
                stdout,
                stderr);
        }
        catch
        {
            if (started && !process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }

            throw;
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Winget upgrade --all failed with exit code {process.ExitCode}.");
        }
    }

    public async Task<IReadOnlyList<AppPackageResult>> InstallAsync(
        IReadOnlyList<AppDefinition> apps,
        int maxConcurrency = 2,
        IProgress<ExecutionLogEntry>? progress = null,
        IProgress<AppPackageProgress>? statusProgress = null,
        CancellationToken cancellationToken = default)
    {
        return await RunAsync(
            apps,
            "install",
            maxConcurrency,
            progress,
            statusProgress,
            cancellationToken);
    }

    public async Task<IReadOnlyList<AppPackageResult>> UninstallAsync(
        IReadOnlyList<AppDefinition> apps,
        int maxConcurrency = 2,
        IProgress<ExecutionLogEntry>? progress = null,
        IProgress<AppPackageProgress>? statusProgress = null,
        CancellationToken cancellationToken = default)
    {
        return await RunAsync(
            apps,
            "uninstall",
            maxConcurrency,
            progress,
            statusProgress,
            cancellationToken);
    }

    private static async Task<IReadOnlyList<AppPackageResult>> RunAsync(
        IReadOnlyList<AppDefinition> apps,
        string action,
        int maxConcurrency,
        IProgress<ExecutionLogEntry>? progress,
        IProgress<AppPackageProgress>? statusProgress,
        CancellationToken cancellationToken)
    {
        if (maxConcurrency is < 1 or > 4)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxConcurrency), "Parallel installs are limited to 1-4 workers.");
        }

        if (apps.Count == 0)
        {
            throw new ArgumentException("Select at least one package.", nameof(apps));
        }

        if (apps.Any(app => string.IsNullOrWhiteSpace(app.WingetId) ||
                            app.WingetId.Any(character =>
                                !char.IsAsciiLetterOrDigit(character) &&
                                character is not ('.' or '_' or '-' or '+'))) ||
            apps.Select(app => app.WingetId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count() != apps.Count)
        {
            throw new InvalidDataException(
                "The package queue contains an invalid or duplicate Winget package ID.");
        }

        using var semaphore = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        var completed = 0;
        var tasks = apps.Select(async app =>
        {
            await semaphore.WaitAsync(cancellationToken);
            try
            {
                var result = await RunOneAsync(app, action, progress, cancellationToken);
                var finished = Interlocked.Increment(ref completed);
                statusProgress?.Report(new AppPackageProgress(
                    finished,
                    apps.Count,
                    app.Name,
                    result.Succeeded,
                    result.Succeeded
                        ? $"{(action == "install" ? "Installed" : "Uninstalled")} {app.Name}."
                        : result.Error ?? $"{action} failed for {app.Name}."));
                return result;
            }
            finally
            {
                semaphore.Release();
            }
        }).ToArray();

        return await Task.WhenAll(tasks);
    }

    private static async Task<AppPackageResult> RunOneAsync(
        AppDefinition app,
        string action,
        IProgress<ExecutionLogEntry>? progress,
        CancellationToken cancellationToken)
    {
        const string executable = "winget.exe";
        var arguments = action == "install"
            ? new[]
            {
                action, "--id", app.WingetId, "--exact", "--source", "winget",
                "--silent", "--accept-package-agreements", "--accept-source-agreements",
                "--disable-interactivity"
            }
            : new[]
            {
                action, "--id", app.WingetId, "--exact", "--source", "winget",
                "--silent", "--disable-interactivity"
            };
        var startInfo = CreateStartInfo(executable, arguments);

        progress?.Report(new ExecutionLogEntry(
            DateTimeOffset.Now,
            ExecutionLogLevel.Command,
            $"{executable} {string.Join(' ', arguments)}"));
        progress?.Report(new ExecutionLogEntry(
            DateTimeOffset.Now,
            ExecutionLogLevel.Output,
            $"Queued {action}: {app.Name} ({app.WingetId})."));

        using var process = new Process { StartInfo = startInfo };
        var started = false;
        try
        {
            if (!process.Start())
            {
                throw new InvalidOperationException("winget.exe could not be started.");
            }

            started = true;
            var stdout = PumpLinesAsync(process.StandardOutput, app, progress, cancellationToken);
            var stderr = PumpLinesAsync(process.StandardError, app, progress, cancellationToken);
            await Task.WhenAll(
                process.WaitForExitAsync(cancellationToken),
                stdout,
                stderr);

            if (process.ExitCode != 0)
            {
                var error = $"Winget {action} failed for {app.WingetId} with exit code {process.ExitCode}.";
                Report(progress, ExecutionLogLevel.Error, error);
                return new AppPackageResult(app.Id, false, error);
            }

            Report(progress, ExecutionLogLevel.Output, $"{(action == "install" ? "Installed" : "Uninstalled")} {app.Name}.");
            return new AppPackageResult(app.Id, true, null);
        }
        catch (Exception exception)
        {
            if (started && !process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }

            if (exception is OperationCanceledException)
            {
                throw;
            }

            var error = $"Could not {action} {app.WingetId}: {exception.Message}";
            Report(progress, ExecutionLogLevel.Error, error);
            return new AppPackageResult(app.Id, false, error);
        }
    }

    private static async Task PumpLinesAsync(
        StreamReader reader,
        AppDefinition app,
        IProgress<ExecutionLogEntry>? progress,
        CancellationToken cancellationToken)
    {
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            Report(progress, ExecutionLogLevel.Output, $"{app.Name}: {line}");
        }
    }

    private static async Task PumpLinesAsync(
        StreamReader reader,
        string source,
        IProgress<ExecutionLogEntry>? progress,
        CancellationToken cancellationToken)
    {
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            Report(progress, ExecutionLogLevel.Output, $"{source}: {line}");
        }
    }

    private static ProcessStartInfo CreateStartInfo(
        string executable,
        IEnumerable<string> arguments)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    private static void Report(
        IProgress<ExecutionLogEntry>? progress,
        ExecutionLogLevel level,
        string message) =>
        progress?.Report(new ExecutionLogEntry(DateTimeOffset.Now, level, message));
}
