using System.Text.Json.Serialization;

namespace Aegis.Core.Models;

public sealed record AppDefinition
{
    public string Id { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string Category { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    public string WingetId { get; init; } = string.Empty;

    [JsonIgnore]
    public bool IsSelected { get; set; }
}
