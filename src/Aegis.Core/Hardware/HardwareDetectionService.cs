using System.Text.Json;
using Aegis.Core.Execution;
using Aegis.Core.Models;

namespace Aegis.Core.Hardware;

public sealed class HardwareDetectionService(PowerShellRunner? runner = null)
{
    private const string ProbeScript = """
        $ErrorActionPreference = 'Stop'
        $computer = Get-CimInstance -ClassName Win32_ComputerSystem
        $os = Get-CimInstance -ClassName Win32_OperatingSystem
        $enclosure = Get-CimInstance -ClassName Win32_SystemEnclosure
        $battery = @(Get-CimInstance -ClassName Win32_Battery -ErrorAction SilentlyContinue).Count -gt 0
        $portableChassis = @(8, 9, 10, 11, 12, 14, 18, 21, 30, 31, 32)
        $isPortable = $battery -or (@($enclosure.ChassisTypes | Where-Object { $_ -in $portableChassis }).Count -gt 0)
        $gpus = @(Get-CimInstance -ClassName Win32_VideoController | ForEach-Object {
            "$($_.Name) [$($_.AdapterCompatibility)]"
        })
        $disks = @()
        if (Get-Command Get-PhysicalDisk -ErrorAction SilentlyContinue) {
            $disks = @(Get-PhysicalDisk | ForEach-Object {
                "$($_.FriendlyName) [$($_.MediaType)]"
            })
        }
        [pscustomobject]@{
            ComputerModel = $computer.Model
            OperatingSystem = $os.Caption
            BuildNumber = [int]$os.BuildNumber
            TotalMemoryGiB = [math]::Round($computer.TotalPhysicalMemory / 1GB, 1)
            HasBattery = $isPortable
            Gpus = $gpus
            StorageDevices = $disks
        } | ConvertTo-Json -Compress -Depth 4
        """;

    private readonly PowerShellRunner _runner = runner ?? new PowerShellRunner();

    public async Task<SystemSpecs> DetectAsync(
        IProgress<ExecutionLogEntry>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "Hardware detection requires Windows 10 or Windows 11.");
        }

        var json = await _runner.ExecuteCaptureAsync(
            ProbeScript,
            progress,
            cancellationToken);
        return JsonSerializer.Deserialize<SystemSpecs>(
                   json,
                   new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
               ?? throw new InvalidDataException(
                   "Windows hardware detection returned an empty result.");
    }
}
