using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using Aegis.Core.Models;

namespace Aegis.Core.Execution;

public enum TweakOperation
{
    Apply,
    Revert
}

public sealed class TweakExecutionService(
    PowerShellRunner? runner = null,
    RegistryCommandPolicy? commandPolicy = null)
{
    private readonly PowerShellRunner _runner = runner ?? new PowerShellRunner();
    private readonly RegistryCommandPolicy _commandPolicy =
        commandPolicy ?? new RegistryCommandPolicy();

    public static TweakCatalog LoadCatalog(string path)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false
        };
        options.Converters.Add(new JsonStringEnumConverter());

        var json = File.ReadAllText(path);
        var catalog = JsonSerializer.Deserialize<TweakCatalog>(json, options)
            ?? throw new InvalidDataException("The tweak catalog is empty or invalid.");
        if (catalog.SchemaVersion != 1)
        {
            throw new InvalidDataException(
                $"Unsupported tweak catalog schema version: {catalog.SchemaVersion}.");
        }

        var policy = new RegistryCommandPolicy();
        foreach (var tweak in catalog.Tweaks)
        {
            policy.Validate(tweak);
        }

        return catalog;
    }

    public IReadOnlyList<string> PreviewCommands(
        TweakDefinition tweak,
        TweakOperation operation)
    {
        _commandPolicy.Validate(tweak);
        return BuildScript(tweak, operation, DateTimeOffset.UtcNow);
    }

    public async Task ExecuteAsync(
        TweakDefinition tweak,
        TweakOperation operation,
        IProgress<ExecutionLogEntry>? progress = null,
        CancellationToken cancellationToken = default)
    {
        _commandPolicy.Validate(tweak);
        EnsureAdministrator();
        var script = BuildScript(tweak, operation, DateTimeOffset.UtcNow);
        await _runner.ExecuteAsync(script, progress, cancellationToken);
    }

    private static IReadOnlyList<string> BuildScript(
        TweakDefinition tweak,
        TweakOperation operation,
        DateTimeOffset timestamp)
    {
        if (!Enum.IsDefined(operation))
        {
            throw new ArgumentOutOfRangeException(nameof(operation));
        }

        var commands = operation == TweakOperation.Apply
            ? tweak.ApplyCommands
            : tweak.RevertCommands;
        var safeId = tweak.Id;
        var stamp = $"{timestamp:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}";
        var script = new List<string>
        {
            "$ErrorActionPreference = 'Stop'",
            $"Checkpoint-Computer -Description 'Aegis {safeId} {operation}' -RestorePointType 'MODIFY_SETTINGS'",
            "New-Item -ItemType Directory -Path \"$env:ProgramData\\Aegis\\Backups\" -Force | Out-Null"
        };

        for (var index = 0; index < tweak.RegistryBackupKeys.Count; index++)
        {
            var registryKey = tweak.RegistryBackupKeys[index];
            var backupName = $"Aegis_{safeId}_{stamp}_{index + 1:D2}.reg";
            script.Add(
                $"reg.exe export '{registryKey}' \"$env:ProgramData\\Aegis\\Backups\\{backupName}\" /y");
            script.Add(
                $"if ($LASTEXITCODE -ne 0) {{ throw 'Registry backup failed for {registryKey}.' }}");
        }

        script.AddRange(commands);
        return script;
    }

    private static void EnsureAdministrator()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "Tweak execution is supported on Windows 10 and Windows 11 only.");
        }

        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        if (!principal.IsInRole(WindowsBuiltInRole.Administrator))
        {
            throw new UnauthorizedAccessException(
                "Run Aegis as an administrator to create a restore point, back up registry keys, and apply tweaks.");
        }
    }
}
