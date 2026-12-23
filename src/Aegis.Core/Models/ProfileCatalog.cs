namespace Aegis.Core.Models;

public sealed record ProfileCatalog
{
    public int SchemaVersion { get; init; }

    public IReadOnlyList<ProfileDefinition> Profiles { get; init; } = [];
}
