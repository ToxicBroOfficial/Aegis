using System.Diagnostics;

namespace Aegis.Core.Execution;

public sealed class PowerShellRunner
{
    private const string PowerShellRelativePath =
        @"WindowsPowerShell\v1.0\powershell.exe";

    public async Task ExecuteAsync(
        IReadOnlyList<string> scriptLines,
        IProgress<ExecutionLogEntry>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "The Aegis PowerShell engine runs on Windows only.");
        }

        var systemDirectory = Environment.GetFolderPath(
            Environment.SpecialFolder.System);
        var executable = Path.Combine(systemDirectory, PowerShellRelativePath);
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add("-NoLogo");
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-Command");
        startInfo.ArgumentList.Add("-");

        using var process = new Process { StartInfo = startInfo };
        progress?.Report(NewEntry(
            ExecutionLogLevel.Command,
            $"{executable} -NoLogo -NoProfile -NonInteractive -Command -"));

        foreach (var line in scriptLines)
        {
            progress?.Report(NewEntry(ExecutionLogLevel.Command, line));
        }

        if (!process.Start())
        {
            throw new InvalidOperationException("PowerShell could not be started.");
        }

        var standardOutput = PumpAsync(
            process.StandardOutput,
            ExecutionLogLevel.Output,
            progress,
            cancellationToken);
        var standardError = PumpAsync(
            process.StandardError,
            ExecutionLogLevel.Error,
            progress,
            cancellationToken);

        try
        {
            await process.StandardInput.WriteAsync(
                string.Join(Environment.NewLine, scriptLines).AsMemory(),
                cancellationToken);
            process.StandardInput.Close();

            await Task.WhenAll(
                process.WaitForExitAsync(cancellationToken),
                standardOutput,
                standardError);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }

            throw;
        }

        if (process.ExitCode != 0)
        {
            throw new PowerShellExecutionException(
                $"PowerShell exited with code {process.ExitCode}. Review the live log for details.",
                process.ExitCode);
        }
    }

    private static async Task PumpAsync(
        StreamReader reader,
        ExecutionLogLevel level,
        IProgress<ExecutionLogEntry>? progress,
        CancellationToken cancellationToken)
    {
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            progress?.Report(NewEntry(level, line));
        }
    }

    private static ExecutionLogEntry NewEntry(
        ExecutionLogLevel level,
        string message) =>
        new(DateTimeOffset.Now, level, message);
}
