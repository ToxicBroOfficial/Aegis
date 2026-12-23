namespace Aegis.Core.Execution;

public sealed class PowerShellExecutionException(
    string message,
    int exitCode) : Exception(message)
{
    public int ExitCode { get; } = exitCode;
}
