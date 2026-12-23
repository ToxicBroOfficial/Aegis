namespace Aegis.Core.Models;

public sealed record AppCatalog
{
    public int SchemaVersion { get; init; }

    public IReadOnlyList<AppDefinition> Apps { get; init; } = [];
}
