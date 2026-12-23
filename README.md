# Aegis

Aegis is an open-source Windows 10/11 utility foundation for privacy and performance settings, designed around previewable changes and safe rollback.

## Architecture

```text
src/
  Aegis.App/       WPF presentation layer; UI work stays asynchronous
  Aegis.Core/      JSON catalog, command policy, backup orchestration, PowerShell runner
    Data/          tweaks.json, apps.json, features.json
schemas/           JSON Schema for catalog authoring and validation
```

The UI consumes catalog data and calls the core service; it does not contain tweak-specific logic. The first implementation deliberately limits execution to a hard-coded allow-list of current-user registry DWORDs. JSON cannot introduce arbitrary PowerShell, service changes, AppX removals, or writes to Windows Update, Xbox services, Microsoft Store, or Defender.

## Safety contract

- Preview is the default. The preview path only renders the exact PowerShell script; it performs no system changes.
- Before apply **or revert**, the engine requires an elevated process, creates a System Restore Point, then exports each touched registry key to a timestamped `.reg` file under `%ProgramData%\Aegis\Backups`.
- A failed restore point or registry export stops execution before any tweak command runs. The runner reports PowerShell output and errors asynchronously, and cancellation terminates the child process.
- Revert commands are explicit catalog entries, not inferred inverses. The initial examples restore the documented Windows defaults.
- Adding commands requires updating the compiled allow-list; catalog changes alone cannot expand the executable command surface.

System Restore may be disabled or Windows may rate-limit restore-point creation. In either case Aegis fails closed and does not apply the tweak. Registry backups and restore points are recovery aids, not a substitute for user-reviewed changes.

## Tweak catalog

`src/Aegis.Core/Data/tweaks.json` follows `schemas/tweaks.schema.json`. Each tweak declares apply and revert commands plus the exact keys that must be exported first. Five starter privacy/performance examples are included. `apps.json` and `features.json` establish the data boundaries for later Winget and Windows feature modules.

## Build

Build the cross-platform core with `dotnet build src/Aegis.Core/Aegis.Core.csproj`. The WPF application targets `net8.0-windows` and must be run on Windows. The UI starts in preview mode; unchecking **Dry Run / Preview** is required before Apply or Revert can execute.
