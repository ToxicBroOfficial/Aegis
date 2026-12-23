namespace Aegis.Core.Models;

public sealed record ProfileDefinition
{
    public string Id { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    public bool WarnOnBattery { get; init; }

    public IReadOnlyList<string> TweakIds { get; init; } = [];
}
