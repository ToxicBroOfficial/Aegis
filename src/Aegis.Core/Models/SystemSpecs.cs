namespace Aegis.Core.Models;

public sealed record SystemSpecs
{
    public string ComputerModel { get; init; } = "Unknown";

    public string OperatingSystem { get; init; } = "Unknown";

    public int BuildNumber { get; init; }

    public double TotalMemoryGiB { get; init; }

    public bool HasBattery { get; init; }

    public IReadOnlyList<string> Gpus { get; init; } = [];

    public IReadOnlyList<string> StorageDevices { get; init; } = [];

    public string DeviceType => HasBattery ? "Laptop / battery-powered" : "Desktop / no battery detected";

    public bool IsWindows11 => BuildNumber >= 22000;
}
