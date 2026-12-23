namespace Aegis.Core.Maintenance;

public enum MaintenanceAction
{
    FullSystemRepair,
    ChkdskOnlineScan,
    DismRestoreHealth,
    SfcScan,
    FlushDns,
    ResetWindowsUpdateCache,
    RestoreWindowsUpdateCache,
    BackupDrivers
}
