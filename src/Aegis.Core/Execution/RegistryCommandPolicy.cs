using System.Text.RegularExpressions;
using Aegis.Core.Models;

namespace Aegis.Core.Execution;

public sealed class RegistryCommandPolicy
{
    private static readonly Regex SetDwordCommand = new(
        @"^Set-ItemProperty -Path '(?<path>HKCU:\\[A-Za-z0-9\\._ -]+)' " +
        @"-Name '(?<name>[A-Za-z0-9_]+)' -Value (?<value>[01])$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly HashSet<(string Path, string Name)> AllowedValues =
    [
        (@"HKCU:\Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled"),
        (@"HKCU:\Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled"),
        (@"HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "Start_TrackProgs"),
        (@"HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency"),
        (@"HKCU:\System\GameConfigStore", "GameDVR_Enabled")
    ];

    public void Validate(TweakDefinition tweak)
    {
        if (tweak.ApplyCommands is null ||
            tweak.RevertCommands is null ||
            tweak.RegistryBackupKeys is null)
        {
            throw new InvalidOperationException(
                "The tweak is missing required command or backup lists.");
        }

        if (string.IsNullOrWhiteSpace(tweak.Id) ||
            !Regex.IsMatch(tweak.Id, @"^[a-z0-9-]+$", RegexOptions.CultureInvariant))
        {
            throw new InvalidOperationException("The tweak id is invalid.");
        }

        if (!tweak.RequiresAdministrator)
        {
            throw new InvalidOperationException(
                $"Tweak '{tweak.Id}' must declare that it requires administrator privileges.");
        }

        var apply = ParseCommands(tweak.ApplyCommands, "apply");
        var revert = ParseCommands(tweak.RevertCommands, "revert");
        if (apply.Count == 0 || !apply.Keys.ToHashSet().SetEquals(revert.Keys))
        {
            throw new InvalidOperationException(
                $"Tweak '{tweak.Id}' must have matching allow-listed apply and revert commands.");
        }

        if (apply.Any(command => command.Value == revert[command.Key]))
        {
            throw new InvalidOperationException(
                $"Tweak '{tweak.Id}' apply and revert commands must produce different values.");
        }

        var requiredBackupKeys = apply.Keys
            .Select(key => ToNativeRegistryPath(key.Path))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var suppliedBackupKeys = tweak.RegistryBackupKeys
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (tweak.RegistryBackupKeys.Count != suppliedBackupKeys.Count ||
            !requiredBackupKeys.SetEquals(suppliedBackupKeys))
        {
            throw new InvalidOperationException(
                $"Tweak '{tweak.Id}' must back up every registry key it changes, and no unrelated keys.");
        }
    }

    public void ValidateBatch(IReadOnlyList<TweakDefinition> tweaks)
    {
        if (tweaks.Count == 0)
        {
            throw new InvalidOperationException("Select at least one tweak.");
        }

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var values = new HashSet<(string Path, string Name)>();
        foreach (var tweak in tweaks)
        {
            Validate(tweak);
            if (!ids.Add(tweak.Id))
            {
                throw new InvalidOperationException(
                    $"Tweak '{tweak.Id}' appears more than once in the operation.");
            }

            foreach (var key in ParseCommands(tweak.ApplyCommands, "apply").Keys)
            {
                if (!values.Add(key))
                {
                    throw new InvalidOperationException(
                        $"Multiple selected tweaks change '{key.Path}' value '{key.Name}'.");
                }
            }
        }
    }

    public IReadOnlyList<(string Path, string Name)> GetRegistryValueTargets(
        TweakDefinition tweak)
    {
        Validate(tweak);
        return ParseCommands(tweak.ApplyCommands, "apply")
            .Keys
            .ToArray();
    }

    private static Dictionary<(string Path, string Name), int> ParseCommands(
        IReadOnlyList<string> commands,
        string operation)
    {
        var parsed = new Dictionary<(string Path, string Name), int>();
        foreach (var command in commands)
        {
            var match = SetDwordCommand.Match(command);
            if (!match.Success)
            {
                throw new InvalidOperationException(
                    $"A {operation} command is outside the supported registry-command format.");
            }

            var key = (match.Groups["path"].Value, match.Groups["name"].Value);
            if (!AllowedValues.Contains(key) ||
                !parsed.TryAdd(key, int.Parse(match.Groups["value"].Value)))
            {
                throw new InvalidOperationException(
                    $"A {operation} command targets a protected or duplicate registry value.");
            }
        }

        return parsed;
    }

    private static string ToNativeRegistryPath(string path) =>
        "HKCU\\" + path[@"HKCU:\".Length..];
}
