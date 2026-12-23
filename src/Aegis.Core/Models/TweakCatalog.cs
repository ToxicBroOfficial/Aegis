namespace Aegis.Core.Models;

public sealed record TweakCatalog
{
    public int SchemaVersion { get; init; }

    public IReadOnlyList<TweakDefinition> Tweaks { get; init; } = [];
}
