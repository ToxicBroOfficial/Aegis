using System.Security.Principal;
using Aegis.Core.Execution;

namespace Aegis.Core.Maintenance;

public sealed class MaintenanceService(PowerShellRunner? runner = null)
{
    private readonly PowerShellRunner _runner = runner ?? new PowerShellRunner();

    public IReadOnlyList<string> Preview(MaintenanceAction action)
    {
        if (!Enum.IsDefined(action))
        {
            throw new ArgumentOutOfRangeException(nameof(action));
        }

        return GetScript(action);
    }

    public async Task RunAsync(
        MaintenanceAction action,
        IProgress<ExecutionLogEntry>? progress = null,
        CancellationToken cancellationToken = default)
    {
        EnsureAdministrator();
        await _runner.ExecuteAsync(GetScript(action), progress, cancellationToken);
    }

    private static IReadOnlyList<string> GetScript(MaintenanceAction action) =>
        action switch
        {
            MaintenanceAction.FullSystemRepair =>
            [
                "$ErrorActionPreference = 'Stop'",
                "Checkpoint-Computer -Description 'Aegis system repair' -RestorePointType 'MODIFY_SETTINGS'",
                "chkdsk.exe $env:SystemDrive /scan /perf",
                "if ($LASTEXITCODE -notin @(0, 1, 2)) { throw \"CHKDSK scan failed with exit code $LASTEXITCODE; DISM and SFC were not started.\" }",
                "if ($LASTEXITCODE -ne 0) { Write-Warning \"CHKDSK reported status $LASTEXITCODE; review the disk scan output before proceeding.\" }",
                "DISM.exe /Online /Cleanup-Image /RestoreHealth",
                "if ($LASTEXITCODE -ne 0) { throw \"DISM failed with exit code $LASTEXITCODE; SFC was not started.\" }",
                "sfc.exe /scannow",
                "if ($LASTEXITCODE -ne 0) { throw \"SFC finished with exit code $LASTEXITCODE.\" }"
            ],
            MaintenanceAction.ChkdskOnlineScan =>
            [
                "$ErrorActionPreference = 'Stop'",
                "Checkpoint-Computer -Description 'Aegis online disk scan' -RestorePointType 'MODIFY_SETTINGS'",
                "chkdsk.exe $env:SystemDrive /scan /perf",
                "if ($LASTEXITCODE -notin @(0, 1, 2)) { throw \"CHKDSK scan failed with exit code $LASTEXITCODE.\" }",
                "if ($LASTEXITCODE -ne 0) { Write-Warning \"CHKDSK reported status $LASTEXITCODE; review the disk scan output.\" }"
            ],
            MaintenanceAction.DismRestoreHealth =>
            [
                "$ErrorActionPreference = 'Stop'",
                "Checkpoint-Computer -Description 'Aegis DISM repair' -RestorePointType 'MODIFY_SETTINGS'",
                "DISM.exe /Online /Cleanup-Image /RestoreHealth",
                "if ($LASTEXITCODE -ne 0) { throw \"DISM failed with exit code $LASTEXITCODE.\" }"
            ],
            MaintenanceAction.SfcScan =>
            [
                "$ErrorActionPreference = 'Stop'",
                "Checkpoint-Computer -Description 'Aegis SFC scan' -RestorePointType 'MODIFY_SETTINGS'",
                "sfc.exe /scannow",
                "if ($LASTEXITCODE -ne 0) { throw \"SFC finished with exit code $LASTEXITCODE.\" }"
            ],
            MaintenanceAction.FlushDns =>
            [
                "$ErrorActionPreference = 'Stop'",
                "Clear-DnsClientCache"
            ],
            MaintenanceAction.ResetWindowsUpdateCache =>
            [
                "$ErrorActionPreference = 'Stop'",
                "Checkpoint-Computer -Description 'Aegis Windows Update cache reset' -RestorePointType 'MODIFY_SETTINGS'",
                "$stamp = Get-Date -Format 'yyyyMMdd_HHmmss_fff'",
                "$softwareDistribution = Join-Path $env:SystemRoot 'SoftwareDistribution'",
                "$catroot = Join-Path $env:SystemRoot 'System32\\catroot2'",
                "$softwareBackup = Join-Path $env:SystemRoot \"SoftwareDistribution.AegisBackup.$stamp\"",
                "$catrootBackup = Join-Path $env:SystemRoot \"System32\\catroot2.AegisBackup.$stamp\"",
                "$services = @('bits', 'wuauserv', 'cryptsvc')",
                "if (-not (Test-Path -LiteralPath $softwareDistribution) -or -not (Test-Path -LiteralPath $catroot)) { throw 'Windows Update cache folders are missing; no reset was performed.' }",
                "if ((Test-Path -LiteralPath $softwareBackup) -or (Test-Path -LiteralPath $catrootBackup)) { throw 'A cache backup with this timestamp already exists; no reset was performed.' }",
                "$softwareRenamed = $false",
                "$catrootRenamed = $false",
                "try {",
                "  foreach ($service in $services) { Stop-Service -Name $service -Force -ErrorAction Stop }",
                "  if (Test-Path -LiteralPath $softwareDistribution) { Rename-Item -LiteralPath $softwareDistribution -NewName \"SoftwareDistribution.AegisBackup.$stamp\" -ErrorAction Stop }",
                "  $softwareRenamed = $true",
                "  if (Test-Path -LiteralPath $catroot) { Rename-Item -LiteralPath $catroot -NewName \"catroot2.AegisBackup.$stamp\" -ErrorAction Stop }",
                "  $catrootRenamed = $true",
                "  Write-Output \"Windows Update cache backups preserved at: $softwareBackup and $catrootBackup\"",
                "} catch {",
                "  if ($catrootRenamed -and (Test-Path -LiteralPath $catrootBackup)) { Rename-Item -LiteralPath $catrootBackup -NewName 'catroot2' -ErrorAction Stop }",
                "  if ($softwareRenamed -and (Test-Path -LiteralPath $softwareBackup)) { Rename-Item -LiteralPath $softwareBackup -NewName 'SoftwareDistribution' -ErrorAction Stop }",
                "  throw",
                "} finally {",
                "  $restartFailures = @()",
                "  foreach ($service in $services) { try { Start-Service -Name $service -ErrorAction Stop } catch { $restartFailures += \"$service`: $($_.Exception.Message)\" } }",
                "  if ($restartFailures.Count -gt 0) { throw \"Could not restart Windows Update services: $($restartFailures -join '; ')\" }",
                "}"
            ],
            MaintenanceAction.RestoreWindowsUpdateCache =>
            [
                "$ErrorActionPreference = 'Stop'",
                "Checkpoint-Computer -Description 'Aegis restore Windows Update cache' -RestorePointType 'MODIFY_SETTINGS'",
                "$root = $env:SystemRoot",
                "$softwareBackup = Get-ChildItem -LiteralPath $root -Directory -Filter 'SoftwareDistribution.AegisBackup.*' | Sort-Object LastWriteTime -Descending | Select-Object -First 1",
                "if ($null -eq $softwareBackup) { throw 'No preserved Windows Update cache backup was found.' }",
                "$suffix = $softwareBackup.Name.Substring('SoftwareDistribution.AegisBackup.'.Length)",
                "$catrootBackup = Join-Path $root \"System32\\catroot2.AegisBackup.$suffix\"",
                "if (-not (Test-Path -LiteralPath $catrootBackup)) { throw 'The matching catroot2 backup is missing; no restore was performed.' }",
                "$softwareCurrent = Join-Path $root 'SoftwareDistribution'",
                "$catrootCurrent = Join-Path $root 'System32\\catroot2'",
                "$restoreStamp = Get-Date -Format 'yyyyMMdd_HHmmss_fff'",
                "$softwareFresh = Join-Path $root \"SoftwareDistribution.AegisFresh.$restoreStamp\"",
                "$catrootFresh = Join-Path $root \"System32\\catroot2.AegisFresh.$restoreStamp\"",
                "if ((Test-Path -LiteralPath $softwareFresh) -or (Test-Path -LiteralPath $catrootFresh)) { throw 'A fresh-cache backup with this timestamp already exists; no restore was performed.' }",
                "$services = @('bits', 'wuauserv', 'cryptsvc')",
                "$softwareCurrentMoved = $false",
                "$catrootCurrentMoved = $false",
                "$softwareBackupRestored = $false",
                "$catrootBackupRestored = $false",
                "try {",
                "  foreach ($service in $services) { Stop-Service -Name $service -Force -ErrorAction Stop }",
                "  if (Test-Path -LiteralPath $softwareCurrent) { Rename-Item -LiteralPath $softwareCurrent -NewName \"SoftwareDistribution.AegisFresh.$restoreStamp\" -ErrorAction Stop; $softwareCurrentMoved = $true }",
                "  if (Test-Path -LiteralPath $catrootCurrent) { Rename-Item -LiteralPath $catrootCurrent -NewName \"catroot2.AegisFresh.$restoreStamp\" -ErrorAction Stop; $catrootCurrentMoved = $true }",
                "  Rename-Item -LiteralPath $softwareBackup.FullName -NewName 'SoftwareDistribution' -ErrorAction Stop",
                "  $softwareBackupRestored = $true",
                "  Rename-Item -LiteralPath $catrootBackup -NewName 'catroot2' -ErrorAction Stop",
                "  $catrootBackupRestored = $true",
                "  Write-Output \"Restored preserved Windows Update cache backup $suffix; replaced caches remain preserved with the AegisFresh prefix.\"",
                "} catch {",
                "  if ($catrootBackupRestored -and (Test-Path -LiteralPath $catrootCurrent)) { Rename-Item -LiteralPath $catrootCurrent -NewName \"catroot2.AegisBackup.$suffix\" -ErrorAction Stop }",
                "  if ($catrootCurrentMoved -and (Test-Path -LiteralPath $catrootFresh)) { Rename-Item -LiteralPath $catrootFresh -NewName 'catroot2' -ErrorAction Stop }",
                "  if ($softwareBackupRestored -and (Test-Path -LiteralPath $softwareCurrent)) { Rename-Item -LiteralPath $softwareCurrent -NewName \"SoftwareDistribution.AegisBackup.$suffix\" -ErrorAction Stop }",
                "  if ($softwareCurrentMoved -and (Test-Path -LiteralPath $softwareFresh)) { Rename-Item -LiteralPath $softwareFresh -NewName 'SoftwareDistribution' -ErrorAction Stop }",
                "  throw",
                "} finally {",
                "  $restartFailures = @()",
                "  foreach ($service in $services) { try { Start-Service -Name $service -ErrorAction Stop } catch { $restartFailures += \"$service`: $($_.Exception.Message)\" } }",
                "  if ($restartFailures.Count -gt 0) { throw \"Could not restart Windows Update services: $($restartFailures -join '; ')\" }",
                "}"
            ],
            MaintenanceAction.BackupDrivers =>
            [
                "$ErrorActionPreference = 'Stop'",
                "$destination = Join-Path ([Environment]::GetFolderPath('Desktop')) ('Aegis-Drivers-' + (Get-Date -Format 'yyyyMMdd_HHmmss'))",
                "New-Item -ItemType Directory -Path $destination -ErrorAction Stop | Out-Null",
                "Export-WindowsDriver -Online -Destination $destination -ErrorAction Stop | Out-Null",
                "Write-Output \"Driver backup saved to $destination\""
            ],
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };

    private static void EnsureAdministrator()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "System maintenance requires Windows 10 or Windows 11.");
        }

        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            throw new UnauthorizedAccessException(
                "Run Aegis as an administrator to perform system maintenance.");
        }
    }
}
