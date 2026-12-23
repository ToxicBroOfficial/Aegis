namespace Aegis.Core.Models;

public sealed record AegisConfiguration
{
    public int SchemaVersion { get; init; } = 1;

    public string? ProfileId { get; init; }

    public IReadOnlyList<string> TweakIds { get; init; } = [];

    public IReadOnlyList<string> AppIds { get; init; } = [];
}
