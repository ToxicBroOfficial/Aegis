namespace Aegis.Core.Models;

public sealed record TweakDefinition
{
    public string Id { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string Category { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    public string Risk { get; init; } = string.Empty;

    public bool RequiresAdministrator { get; init; }

    public IReadOnlyList<string> Profiles { get; init; } = [];

    public IReadOnlyList<string> RegistryBackupKeys { get; init; } = [];

    public IReadOnlyList<string> ApplyCommands { get; init; } = [];

    public IReadOnlyList<string> RevertCommands { get; init; } = [];
}
