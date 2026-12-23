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
        var executable = GetPowerShellPath();
        var startInfo = CreateStartInfo(executable);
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
        catch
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

    public async Task<string> ExecuteCaptureAsync(
        string script,
        IProgress<ExecutionLogEntry>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var executable = GetPowerShellPath();
        using var process = new Process
        {
            StartInfo = CreateStartInfo(executable)
        };
        progress?.Report(NewEntry(
            ExecutionLogLevel.Command,
            $"{executable} -NoLogo -NoProfile -NonInteractive -Command -"));
        progress?.Report(NewEntry(ExecutionLogLevel.Command, script));
        if (!process.Start())
        {
            throw new InvalidOperationException("PowerShell could not be started.");
        }

        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.StandardInput.WriteAsync(script.AsMemory(), cancellationToken);
            process.StandardInput.Close();
            await Task.WhenAll(
                process.WaitForExitAsync(cancellationToken),
                stdout,
                stderr);
        }
        catch
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }

            throw;
        }

        var output = await stdout;
        var error = await stderr;
        if (!string.IsNullOrWhiteSpace(error))
        {
            progress?.Report(NewEntry(ExecutionLogLevel.Error, error.Trim()));
        }

        if (process.ExitCode != 0)
        {
            throw new PowerShellExecutionException(
                $"PowerShell exited with code {process.ExitCode}: {error.Trim()}",
                process.ExitCode);
        }

        return output.Trim();
    }

    private static ProcessStartInfo CreateStartInfo(string executable)
    {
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
        return startInfo;
    }

    private static string GetPowerShellPath()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "The Aegis PowerShell engine runs on Windows only.");
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            PowerShellRelativePath);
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
