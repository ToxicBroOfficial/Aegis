using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Aegis.Core.Models;

namespace Aegis.Core.Profiles;

public static class ProfileCatalogService
{
    public static ProfileCatalog Load(
        string path,
        IReadOnlySet<string> knownTweakIds)
    {
        var catalog = JsonSerializer.Deserialize<ProfileCatalog>(
            File.ReadAllText(path),
            new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
            })
            ?? throw new InvalidDataException("The profile catalog is empty or invalid.");
        if (catalog.SchemaVersion != 1)
        {
            throw new InvalidDataException(
                $"Unsupported profile catalog schema version: {catalog.SchemaVersion}.");
        }

        if (catalog.Profiles is null)
        {
            throw new InvalidDataException("The profile catalog has no profiles array.");
        }

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in catalog.Profiles)
        {
            if (profile is null ||
                string.IsNullOrWhiteSpace(profile.Id) ||
                string.IsNullOrWhiteSpace(profile.Name) ||
                string.IsNullOrWhiteSpace(profile.Description) ||
                profile.TweakIds is null ||
                !Regex.IsMatch(profile.Id, @"^[a-z0-9-]+$") ||
                !ids.Add(profile.Id) ||
                profile.TweakIds.Distinct(StringComparer.OrdinalIgnoreCase).Count() !=
                profile.TweakIds.Count ||
                profile.TweakIds.Any(id =>
                    string.IsNullOrWhiteSpace(id) || !knownTweakIds.Contains(id)))
            {
                throw new InvalidDataException(
                    $"Profile '{profile?.Id ?? "(null)"}' has an invalid ID, duplicate ID, or unknown tweak reference.");
            }
        }

        return catalog;
    }
}
