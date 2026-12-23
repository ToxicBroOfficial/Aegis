# WinUtil research and Aegis gap analysis

Research snapshot: ChrisTitusTech/winutil commit [`aae4578`](https://github.com/ChrisTitusTech/winutil/commit/aae4578), dated 2026-12-21, and the [official WinUtil docs](https://winutil.christitus.com/). This is a bounded repository snapshot, not a claim that WinUtil's main branch will remain unchanged.

## Verified WinUtil capabilities

- The [README](https://github.com/ChrisTitusTech/winutil/blob/aae4578/README.md) describes a single admin-run UI for application installs, debloating/tweaks, troubleshooting/configuration, and Windows Update configuration. Its automation presets are Standard, Minimal, and Advanced; `config/preset.json` also defines AppxDefault.
- The [project contract](https://github.com/ChrisTitusTech/winutil/blob/aae4578/SPEC.md) describes a modular PowerShell/WPF source tree compiled into one PowerShell script, JSON-backed app/tweak/feature/preset catalogs, runspaces for long work, and undo metadata for registry and service tweaks.
- The app catalog at [`config/applications.json`](https://github.com/ChrisTitusTech/winutil/blob/aae4578/config/applications.json) contains 242 package entries in the inspected snapshot. Its application navigation includes install, uninstall, upgrade-all, WinGet, and Chocolatey actions.
- WinUtil has a one-at-a-time job queue: `functions/private/Start-WinUtilNextQueuedJob.ps1` provides queued job handoff, queue reorder, and removal/cancellation before start.
- `functions/public/Invoke-WPFSystemRepair.ps1` runs CHKDSK online scan, DISM image repair, then SFC, with step-specific exit-code handling. Update configuration actions include restoring Windows Update defaults, including policy values and service/task behavior.
- WinUtil's public docs say most tweaks can be undone; its JSON tweak catalog includes original registry values and service states where supported.

## What Aegis adds in this implementation

- A compiled allow-list accepts only reviewed current-user DWORD commands. Catalog JSON cannot inject PowerShell, remove AppX packages, change services, or target Windows Update, Xbox services, Microsoft Store, or Defender.
- Every tweak apply/revert plan places a restore point and timestamped registry export before registry-key creation or value mutation. The preview path is non-executing and starts enabled.
- Four curated profiles include a battery-aware gaming warning; the read-only system probe reports OS/build, chassis/battery, RAM, GPU names, and storage media types.
- The app manager starts from a smaller curated list whose IDs were matched against the inspected WinUtil catalog, with exact-ID Winget install/uninstall, upgrade-all, two-worker bounded execution, per-package progress, and cancellation.
- Portable configuration import/export validates schema version and rejects unknown app, tweak, or profile IDs.
- Maintenance covers online disk scan, DISM→SFC repair, DNS flush, reversible Windows Update cache-folder preservation/restoration, and driver export.

## Remaining gaps (do not describe Aegis as feature-complete)

Aegis does not currently have Windows Update policy configuration, optional Windows feature install/removal, AppX package management, DNS provider selection/benchmarking, Chocolatey, the broad 242-app catalog, or Windows ISO/USB workflows. Its general operation UI currently executes one selected operation at a time; the Winget package queue is parallel and cancellable, but does not yet expose per-item reorder/cancel controls like WinUtil's generic queued-job UI. Aegis also has not yet been run on a Windows machine, so OS-specific process and restore-point behavior still needs Windows validation.

These are intentional follow-up areas, not hidden parity claims. Each should be implemented only with schema validation, exact preview output, protected-dependency rules, state capture, per-item undo, and Windows integration tests.
