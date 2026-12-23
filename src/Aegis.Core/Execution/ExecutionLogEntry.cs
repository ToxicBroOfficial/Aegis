namespace Aegis.Core.Execution;

public enum ExecutionLogLevel
{
    Command,
    Output,
    Error
}

public sealed record ExecutionLogEntry(
    DateTimeOffset Timestamp,
    ExecutionLogLevel Level,
    string Message);
