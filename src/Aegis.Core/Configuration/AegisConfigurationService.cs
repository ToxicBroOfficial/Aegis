using System.Text.Json;
using System.Text.Json.Serialization;
using Aegis.Core.Models;

namespace Aegis.Core.Configuration;

public static class AegisConfigurationService
{
    public static async Task<AegisConfiguration> ImportAsync(
        string path,
        IReadOnlySet<string> knownTweakIds,
        IReadOnlySet<string> knownAppIds,
        IReadOnlySet<string> knownProfileIds,
        CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(path);
        var configuration = await JsonSerializer.DeserializeAsync<AegisConfiguration>(
            stream,
            new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
            },
            cancellationToken)
            ?? throw new InvalidDataException("The Aegis configuration is empty or invalid.");

        Validate(configuration, knownTweakIds, knownAppIds, knownProfileIds);
        return configuration;
    }

    public static async Task ExportAsync(
        string path,
        AegisConfiguration configuration,
        IReadOnlySet<string> knownTweakIds,
        IReadOnlySet<string> knownAppIds,
        IReadOnlySet<string> knownProfileIds,
        CancellationToken cancellationToken = default)
    {
        Validate(configuration, knownTweakIds, knownAppIds, knownProfileIds);

        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath)
            ?? throw new InvalidOperationException("The export path has no parent directory.");
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $".aegis-{Guid.NewGuid():N}.tmp");

        try
        {
            await using (var stream = new FileStream(
                             temporaryPath,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             4096,
                             FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(
                    stream,
                    configuration,
                    new JsonSerializerOptions
                    {
                        WriteIndented = true,
                        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                    },
                    cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static void Validate(
        AegisConfiguration configuration,
        IReadOnlySet<string> knownTweakIds,
        IReadOnlySet<string> knownAppIds,
        IReadOnlySet<string> knownProfileIds)
    {
        if (configuration.SchemaVersion != 1 ||
            configuration.TweakIds is null ||
            configuration.AppIds is null ||
            (configuration.ProfileId is not null &&
             !knownProfileIds.Contains(configuration.ProfileId)) ||
            configuration.TweakIds.Any(id => !knownTweakIds.Contains(id)) ||
            configuration.AppIds.Any(id => !knownAppIds.Contains(id)) ||
            configuration.TweakIds.Distinct(StringComparer.OrdinalIgnoreCase).Count() !=
            configuration.TweakIds.Count ||
            configuration.AppIds.Distinct(StringComparer.OrdinalIgnoreCase).Count() !=
            configuration.AppIds.Count)
        {
            throw new InvalidDataException(
                "The configuration has an unsupported schema or contains unknown/duplicate selections.");
        }
    }
}
