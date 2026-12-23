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
            AllowTrailingCommas = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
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

        if (catalog.Tweaks is null)
        {
            throw new InvalidDataException("The tweak catalog has no tweaks array.");
        }

        var policy = new RegistryCommandPolicy();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tweak in catalog.Tweaks)
        {
            if (tweak is null ||
                string.IsNullOrWhiteSpace(tweak.Name) ||
                tweak.Category is not ("Privacy" or "Performance" or "Services" or "AppX" or "Windows") ||
                string.IsNullOrWhiteSpace(tweak.Description) ||
                tweak.Risk is not ("Low" or "Moderate" or "High") ||
                !ids.Add(tweak.Id) ||
                tweak.Profiles is null ||
                tweak.RegistryBackupKeys is null)
            {
                throw new InvalidDataException(
                    $"The tweak catalog contains invalid or duplicate entry '{tweak?.Id ?? "(null)"}'.");
            }

            policy.Validate(tweak);
        }

        return catalog;
    }

    public IReadOnlyList<string> PreviewCommands(
        TweakDefinition tweak,
        TweakOperation operation)
    {
        return PreviewBatchCommands([tweak], operation);
    }

    public IReadOnlyList<string> PreviewBatchCommands(
        IReadOnlyList<TweakDefinition> tweaks,
        TweakOperation operation)
    {
        _commandPolicy.ValidateBatch(tweaks);
        return BuildScript(tweaks, operation, DateTimeOffset.UtcNow);
    }

    public async Task ExecuteAsync(
        TweakDefinition tweak,
        TweakOperation operation,
        IProgress<ExecutionLogEntry>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await ExecuteBatchAsync([tweak], operation, progress, cancellationToken);
    }

    public async Task ExecuteBatchAsync(
        IReadOnlyList<TweakDefinition> tweaks,
        TweakOperation operation,
        IProgress<ExecutionLogEntry>? progress = null,
        CancellationToken cancellationToken = default)
    {
        _commandPolicy.ValidateBatch(tweaks);
        EnsureAdministrator();
        var script = BuildScript(tweaks, operation, DateTimeOffset.UtcNow);
        await _runner.ExecuteAsync(script, progress, cancellationToken);
    }

    private IReadOnlyList<string> BuildScript(
        IReadOnlyList<TweakDefinition> tweaks,
        TweakOperation operation,
        DateTimeOffset timestamp)
    {
        if (!Enum.IsDefined(operation))
        {
            throw new ArgumentOutOfRangeException(nameof(operation));
        }

        var commands = tweaks
            .Select(tweak => operation == TweakOperation.Apply
                ? tweak.ApplyCommands
                : tweak.RevertCommands)
            .ToArray();
        var valueTargets = tweaks
            .Select(_commandPolicy.GetRegistryValueTargets)
            .ToArray();
        var safeId = tweaks[0].Id;
        var stamp = $"{timestamp:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}";
        var script = new List<string>
        {
            "$ErrorActionPreference = 'Stop'",
            $"Checkpoint-Computer -Description 'Aegis {safeId} batch {operation}' -RestorePointType 'MODIFY_SETTINGS'",
            "New-Item -ItemType Directory -Path \"$env:ProgramData\\Aegis\\Backups\" -Force | Out-Null",
            "$registryBackupStates = [System.Collections.Generic.List[object]]::new()"
        };

        var registryKeys = tweaks
            .SelectMany(tweak => tweak.RegistryBackupKeys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        for (var index = 0; index < registryKeys.Length; index++)
        {
            var registryKey = registryKeys[index];
            var providerPath = "HKCU:\\" + registryKey[@"HKCU\".Length..];
            var backupName = $"Aegis_{safeId}_batch{tweaks.Count}_{stamp}_{index + 1:D2}.reg";
            var backupPath = $"$env:ProgramData\\Aegis\\Backups\\{backupName}";
            script.Add($"if (Test-Path -LiteralPath '{providerPath}') {{");
            script.Add($"  reg.exe export '{registryKey}' \"{backupPath}\" /y");
            script.Add(
                $"  if ($LASTEXITCODE -ne 0) {{ throw 'Registry backup failed for {registryKey}.' }}");
            script.Add(
                $"  $registryBackupStates.Add([pscustomobject]@{{ RegistryPath = '{providerPath}'; BackupPath = \"{backupPath}\"; Existed = $true }}) | Out-Null");
            script.Add("} else {");
            script.Add(
                $"  @('Windows Registry Editor Version 5.00', '') | Set-Content -LiteralPath \"{backupPath}\" -Encoding Unicode");
            script.Add($"  Write-Output 'Registry key {registryKey} was absent; absence recorded in {backupName}.'");
            script.Add(
                $"  $registryBackupStates.Add([pscustomobject]@{{ RegistryPath = '{providerPath}'; BackupPath = \"{backupPath}\"; Existed = $false }}) | Out-Null");
            script.Add("}");
        }

        script.Add("$modifiedRegistryPaths = [System.Collections.Generic.List[string]]::new()");
        script.Add("$modifiedRegistryValues = [System.Collections.Generic.List[object]]::new()");
        script.Add("$rollbackErrors = [System.Collections.Generic.List[string]]::new()");
        script.Add("try {");
        for (var index = 0; index < tweaks.Count; index++)
        {
            foreach (var registryKey in tweaks[index].RegistryBackupKeys)
            {
                var providerPath = "HKCU:\\" + registryKey[@"HKCU\".Length..];
                script.Add(
                    $"  if (-not $modifiedRegistryPaths.Contains('{providerPath}')) {{ $modifiedRegistryPaths.Add('{providerPath}') | Out-Null }}");
                script.Add(
                    $"  if (-not (Test-Path -LiteralPath '{providerPath}')) {{ New-Item -Path '{providerPath}' -Force | Out-Null }}");
            }

            foreach (var valueTarget in valueTargets[index])
            {
                var providerPath = "HKCU:\\" + valueTarget.Path[@"HKCU:\".Length..];
                script.Add(
                    $"  $modifiedRegistryValues.Add([pscustomobject]@{{ RegistryPath = '{providerPath}'; Name = '{valueTarget.Name}' }}) | Out-Null");
            }

            script.AddRange(commands[index]);
        }

        script.Add("} catch {");
        script.Add("  $operationError = $_");
        script.Add("  for ($i = $modifiedRegistryPaths.Count - 1; $i -ge 0; $i--) {");
        script.Add("    $registryPath = $modifiedRegistryPaths[$i]");
        script.Add("    $backupState = $registryBackupStates | Where-Object { $_.RegistryPath -eq $registryPath } | Select-Object -First 1");
        script.Add("    try {");
        script.Add("      if ($backupState.Existed) {");
        script.Add("        $registryValueNames = $modifiedRegistryValues | Where-Object { $_.RegistryPath -eq $registryPath } | Select-Object -ExpandProperty Name -Unique");
        script.Add("        foreach ($valueName in $registryValueNames) {");
        script.Add("          $registryKey = Get-Item -LiteralPath $registryPath -ErrorAction Stop");
        script.Add("          if ($registryKey.GetValueNames() -contains $valueName) { Remove-ItemProperty -LiteralPath $registryPath -Name $valueName -ErrorAction Stop }");
        script.Add("        }");
        script.Add("        reg.exe import \"$($backupState.BackupPath)\"");
        script.Add("        if ($LASTEXITCODE -ne 0) { throw \"Registry rollback failed for $registryPath.\" }");
        script.Add("      } else {");
        script.Add("        if (Test-Path -LiteralPath $registryPath) { Remove-Item -LiteralPath $registryPath -Recurse -Force -ErrorAction Stop }");
        script.Add("      }");
        script.Add("    } catch { $rollbackErrors.Add($_.Exception.Message) | Out-Null }");
        script.Add("  }");
        script.Add("  }");
        script.Add("  if ($rollbackErrors.Count -gt 0) { throw \"Operation failed: $($operationError.Exception.Message); rollback incomplete: $($rollbackErrors -join '; ')\" }");
        script.Add("  throw $operationError");
        script.Add("}");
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
