using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Aegis.Core.Models;

namespace Aegis.Core.Apps;

public static partial class AppCatalogService
{
    public static AppCatalog Load(string path)
    {
        var json = File.ReadAllText(path);
        ValidateJsonShape(json);
        var catalog = JsonSerializer.Deserialize<AppCatalog>(
            json,
            new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
            })
            ?? throw new InvalidDataException("The app catalog is empty or invalid.");

        if (catalog.SchemaVersion != 1)
        {
            throw new InvalidDataException(
                $"Unsupported app catalog schema version: {catalog.SchemaVersion}.");
        }

        if (catalog.Apps is null)
        {
            throw new InvalidDataException("The app catalog has no apps array.");
        }

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var wingetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in catalog.Apps)
        {
            if (app is null ||
                string.IsNullOrWhiteSpace(app.Id) ||
                !Regex.IsMatch(app.Id, @"^[a-z0-9-]+$", RegexOptions.CultureInvariant) ||
                string.IsNullOrWhiteSpace(app.Name) ||
                string.IsNullOrWhiteSpace(app.Category) ||
                string.IsNullOrWhiteSpace(app.Description) ||
                !WingetIdPattern().IsMatch(app.WingetId) ||
                !ids.Add(app.Id) ||
                !wingetIds.Add(app.WingetId))
            {
                throw new InvalidDataException(
                    $"The app catalog contains an invalid or duplicate entry: '{app?.Id ?? "(null)"}'.");
            }
        }

        return catalog;
    }

    private static void ValidateJsonShape(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        EnsureProperties(root, "schemaVersion", "apps");
        if (!root.TryGetProperty("apps", out var apps) ||
            apps.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("The app catalog must contain an apps array.");
        }

        foreach (var app in apps.EnumerateArray())
        {
            EnsureProperties(
                app,
                "id", "name", "category", "description", "wingetId");
        }
    }

    private static void EnsureProperties(
        JsonElement element,
        params string[] allowedProperties)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("The app catalog contains a non-object entry.");
        }

        foreach (var property in element.EnumerateObject())
        {
            if (!allowedProperties.Contains(property.Name, StringComparer.Ordinal))
            {
                throw new InvalidDataException(
                    $"The app catalog contains an unsupported property '{property.Name}'.");
            }
        }
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._+-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex WingetIdPattern();
}
