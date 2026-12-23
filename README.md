# Aegis

Aegis is an open-source Windows 10/11 utility for reversible privacy and performance settings, hardware-aware presets, Winget package management, and system repair.

## Architecture

```text
src/
  Aegis.App/       Dark WPF UI; long-running work stays asynchronous
  Aegis.Core/      Safety policy, hardware probe, command queue, and services
    Data/          tweaks.json, apps.json, features.json, profiles.json
schemas/           JSON Schemas for catalogs and portable configuration
tests/             Cross-platform core smoke and safety checks
docs/              Competitor feature research and current-scope notes
```

The UI consumes JSON catalogs and calls the core service; it contains no tweak-specific commands. The executable command policy is compiled into Aegis, so adding JSON cannot add arbitrary PowerShell, service changes, AppX removals, or writes to Windows Update, Xbox services, Microsoft Store, or Defender.

## Safety and interaction

- Preview is enabled by default and prints the command plan without starting processes.
- Before applying or reverting a tweak, Aegis requires elevation, creates a Windows System Restore Point, then exports each affected registry key to a unique timestamped `.reg` backup under `%ProgramData%\Aegis\Backups`. Existing values are exported; absent keys are recorded as absent and created only after all backups succeed.
- Multi-tweak profiles use one checkpoint and back up all touched keys before making changes. If a batch fails, Aegis restores modified values from the `.reg` snapshots (or removes keys created from an absent state); the explicit user-facing Revert action still applies the reviewed Windows-default commands.
- Tweak commands must match a compiled allow-list of current-user registry DWORDs and include explicit, reviewed revert commands. Backups and restore points are recovery aids, not substitutes for reviewing changes.
- Hardware detection and all PowerShell, Winget, DISM, SFC, and CHKDSK work run asynchronously with live output and a cancellation control. Profiles warn if battery-powered hardware is detected or hardware detection failed.
- Windows Update cache reset stops and restarts its services, preserves old cache directories, and has an explicit restore action. System repair runs online disk scan → DISM → SFC and stops when a step fails.
- Winget uses exact catalog IDs, a bounded two-worker queue, live output, progress, uninstall, upgrade-all, and cancellation. Portable configuration import/export rejects unknown IDs and extra properties.

System Restore can be disabled or rate-limited by Windows. Operations that require a checkpoint fail closed in that case.

## Data catalogs

`src/Aegis.Core/Data/tweaks.json`, `apps.json`, `profiles.json`, and `features.json` keep selectable data separate from UI code. The tweak, app, profile, and portable-config formats are described by JSON Schemas under `schemas/`. The starter app IDs were cross-checked against the researched WinUtil public catalog snapshot.

## Current scope

Aegis now has a stronger safety model and a usable first slice across profiles, apps, and repair, but it does **not** yet match all WinUtil functionality. Windows Update policy controls, optional Windows feature management, AppX removal, DNS-provider benchmarking, Chocolatey, and ISO workflows remain out of scope until each has a reviewed allow-list and rollback design. See [`docs/competitive-analysis.md`](docs/competitive-analysis.md) for the sourced comparison and remaining gaps.

## Build and verification

Build with `dotnet build Aegis.sln`. Run the core tests with `dotnet run --project tests/Aegis.Core.SmokeTests/Aegis.Core.SmokeTests.csproj`. WPF targets `net8.0-windows` and must run on Windows. The UI starts in preview mode; uncheck **Preview only** to execute.
