using Aegis.Core.Apps;
using Aegis.Core.Configuration;
using Aegis.Core.Execution;
using Aegis.Core.Maintenance;
using Aegis.Core.Models;
using Aegis.Core.Profiles;
using System.Text.Json;

var repositoryRoot = Path.GetFullPath(
    Path.Combine(AppContext.BaseDirectory, "../../../../.."));
var dataDirectory = Path.Combine(repositoryRoot, "src", "Aegis.Core", "Data");
var tweakCatalog = TweakExecutionService.LoadCatalog(
    Path.Combine(dataDirectory, "tweaks.json"));
var appCatalog = AppCatalogService.Load(Path.Combine(dataDirectory, "apps.json"));
var tweakIds = tweakCatalog.Tweaks
    .Select(tweak => tweak.Id)
    .ToHashSet(StringComparer.OrdinalIgnoreCase);
var appIds = appCatalog.Apps
    .Select(app => app.Id)
    .ToHashSet(StringComparer.OrdinalIgnoreCase);
var profileCatalog = ProfileCatalogService.Load(
    Path.Combine(dataDirectory, "profiles.json"),
    tweakIds);
var profileIds = profileCatalog.Profiles
    .Select(profile => profile.Id)
    .ToHashSet(StringComparer.OrdinalIgnoreCase);

Require(tweakCatalog.Tweaks.Count == 5, "Expected five starter tweaks.");
Require(appCatalog.Apps.Count >= 10, "Expected a useful starter Winget catalog.");
Require(profileCatalog.Profiles.Count == 4, "Expected four curated profiles.");
Require(
    profileCatalog.Profiles.Single(profile => profile.Id == "competitive-gaming").WarnOnBattery,
    "The gaming profile must warn on battery-powered systems.");

var tweakService = new TweakExecutionService();
foreach (var tweak in tweakCatalog.Tweaks)
{
    var plan = tweakService.PreviewCommands(tweak, TweakOperation.Apply);
    var restorePointIndex = FindIndex(plan, "Checkpoint-Computer ");
    var backupIndexes = FindAllIndexes(plan, "reg.exe export ");
    var keyCreationIndex = FindContainingIndex(plan, "New-Item -Path 'HKCU:\\");
    var mutationIndex = FindIndex(plan, "Set-ItemProperty ");
    Require(restorePointIndex >= 0, $"No restore point was planned for '{tweak.Id}'.");
    Require(backupIndexes.Count == tweak.RegistryBackupKeys.Count,
        $"Missing registry exports for '{tweak.Id}'.");
    Require(keyCreationIndex > backupIndexes.Max(),
        $"Registry keys were created before all backups for '{tweak.Id}'.");
    Require(mutationIndex > keyCreationIndex,
        $"Mutation was planned before registry backups for '{tweak.Id}'.");
    Require(
        plan.Any(line => line.Contains("was absent; absence recorded", StringComparison.Ordinal)),
        $"Missing-key state was not handled for '{tweak.Id}'.");

    var revertPlan = tweakService.PreviewCommands(tweak, TweakOperation.Revert);
    Require(revertPlan.Contains(tweak.RevertCommands[0]),
        $"The explicit revert command is missing for '{tweak.Id}'.");
    Require(FindIndex(revertPlan, "Checkpoint-Computer ") >= 0,
        $"Revert did not request a restore point for '{tweak.Id}'.");
}

var safeProfile = profileCatalog.Profiles.Single(profile => profile.Id == "safe-minimal");
var safeProfileTweaks = tweakCatalog.Tweaks
    .Where(tweak => safeProfile.TweakIds.Contains(
        tweak.Id, StringComparer.OrdinalIgnoreCase))
    .ToArray();
var profilePlan = tweakService.PreviewBatchCommands(
    safeProfileTweaks, TweakOperation.Apply);
Require(
    FindAllIndexes(profilePlan, "Checkpoint-Computer ").Count == 1,
    "A profile must share a single restore point across its tweaks.");
Require(
    FindAllIndexes(profilePlan, "reg.exe export ").Count == safeProfileTweaks.Length,
    "A profile must back up every touched registry key.");
Require(
    profilePlan.Any(line => line.Contains("reg.exe import", StringComparison.Ordinal)) &&
    profilePlan.Any(line => line.Contains("Remove-Item -LiteralPath", StringComparison.Ordinal)),
    "A failed batch must restore existing registry snapshots and remove keys that were absent.");

ExpectInvalidOperationContaining(
    () => tweakService.PreviewBatchCommands(
        [tweakCatalog.Tweaks[0],
         tweakCatalog.Tweaks[0] with { Id = "duplicate-setting" }],
        TweakOperation.Apply),
    "Multiple selected tweaks change",
    "Conflicting tweaks were accepted in a batch.");

var unsafeTweak = tweakCatalog.Tweaks[0] with
{
    ApplyCommands = ["Remove-Item -Path 'HKCU:\\Software\\*' -Recurse"]
};
ExpectInvalidOperation(
    () => tweakService.PreviewCommands(unsafeTweak, TweakOperation.Apply),
    "Arbitrary PowerShell was accepted by the registry policy.");

var maintenance = new MaintenanceService();
var fullRepair = maintenance.Preview(MaintenanceAction.FullSystemRepair);
Require(
    FindIndex(fullRepair, "chkdsk.exe ") < FindIndex(fullRepair, "DISM.exe ") &&
    FindIndex(fullRepair, "DISM.exe ") < FindIndex(fullRepair, "sfc.exe "),
    "The combined repair must scan disk, run DISM, then SFC.");
var resetCache = maintenance.Preview(MaintenanceAction.ResetWindowsUpdateCache);
var restoreCache = maintenance.Preview(MaintenanceAction.RestoreWindowsUpdateCache);
Require(
    FindIndex(resetCache, "Checkpoint-Computer ") >= 0 &&
    resetCache.Any(line => line.Contains("Rename-Item", StringComparison.Ordinal)) &&
    resetCache.Any(line => line.Contains("System32\\catroot2.AegisBackup", StringComparison.Ordinal)),
    "Windows Update cache reset must checkpoint and preserve caches by renaming.");
Require(
    FindIndex(restoreCache, "Checkpoint-Computer ") >= 0 &&
    restoreCache.Any(line => line.Contains("AegisFresh", StringComparison.Ordinal)) &&
    restoreCache.Any(line => line.Contains("System32\\catroot2.AegisBackup", StringComparison.Ordinal)),
    "Cache rollback must checkpoint and preserve the replaced cache folders.");
Require(
    !resetCache.Any(line => line.Contains("Remove-Item", StringComparison.Ordinal)),
    "Windows Update cache reset must not delete user data.");

var queue = new WingetInstallQueue();
await ExpectInvalidDataAsync(
    () => queue.InstallAsync(
        [appCatalog.Apps[0] with { WingetId = "not a package id" }]),
    "The package queue accepted an invalid package ID.");

var temporaryDirectory = Path.Combine(
    Path.GetTempPath(), $"aegis-smoke-{Guid.NewGuid():N}");
Directory.CreateDirectory(temporaryDirectory);
try
{
    var configurationPath = Path.Combine(temporaryDirectory, "aegis.json");
    var configuration = new AegisConfiguration
    {
        ProfileId = "safe-minimal",
        TweakIds = ["disable-advertising-id"],
        AppIds = [appCatalog.Apps[0].Id]
    };
    await AegisConfigurationService.ExportAsync(
        configurationPath,
        configuration,
        tweakIds,
        appIds,
        profileIds);
    var exported = await File.ReadAllTextAsync(configurationPath);
    Require(exported.Contains("\"schemaVersion\"", StringComparison.Ordinal),
        "Exported config must use the documented camelCase schema.");

    var imported = await AegisConfigurationService.ImportAsync(
        configurationPath,
        tweakIds,
        appIds,
        profileIds);
    Require(imported.ProfileId == configuration.ProfileId &&
            imported.TweakIds.SequenceEqual(configuration.TweakIds) &&
            imported.AppIds.SequenceEqual(configuration.AppIds),
        "Configuration import/export did not round-trip.");

    await File.WriteAllTextAsync(
        configurationPath,
        """{"schemaVersion":1,"profileId":"safe-minimal","tweakIds":["not-allow-listed"],"appIds":[]}""");
    await ExpectInvalidDataAsync(
        () => AegisConfigurationService.ImportAsync(
            configurationPath, tweakIds, appIds, profileIds),
        "Import accepted an unknown tweak ID.");

    await File.WriteAllTextAsync(
        configurationPath,
        """{"schemaVersion":1,"profileId":"safe-minimal","tweakIds":[],"appIds":[],"unexpected":true}""");
    await ExpectJsonExceptionAsync(
        () => AegisConfigurationService.ImportAsync(
            configurationPath, tweakIds, appIds, profileIds),
        "Import accepted an unknown configuration property.");

    var invalidAppCatalogPath = Path.Combine(temporaryDirectory, "apps.json");
    await File.WriteAllTextAsync(
        invalidAppCatalogPath,
        """{"schemaVersion":1,"apps":[{"id":"test","name":"Test","category":"Test","description":"Test","wingetId":"Test.Package","isSelected":true}]}""");
    ExpectInvalidData(
        () => AppCatalogService.Load(invalidAppCatalogPath),
        "App catalog accepted a UI-only field.");
}
finally
{
    Directory.Delete(temporaryDirectory, recursive: true);
}

Console.WriteLine("Aegis core safety, queue, profile, maintenance, and config tests passed.");

static int FindIndex(IReadOnlyList<string> commands, string prefix)
{
    for (var index = 0; index < commands.Count; index++)
    {
        if (commands[index].StartsWith(prefix, StringComparison.Ordinal))
        {
            return index;
        }
    }

    return -1;
}

static List<int> FindAllIndexes(IReadOnlyList<string> commands, string prefix) =>
    commands
        .Select((command, index) => (command, index))
        .Where(pair => pair.command.TrimStart().StartsWith(prefix, StringComparison.Ordinal))
        .Select(pair => pair.index)
        .ToList();

static int FindContainingIndex(IReadOnlyList<string> commands, string fragment)
{
    for (var index = 0; index < commands.Count; index++)
    {
        if (commands[index].Contains(fragment, StringComparison.Ordinal))
        {
            return index;
        }
    }

    return -1;
}

static void Require(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

static void ExpectInvalidOperation(Action action, string message)
{
    try
    {
        action();
    }
    catch (InvalidOperationException exception)
        when (exception.Message.Contains("supported registry-command format", StringComparison.Ordinal))
    {
        return;
    }

    throw new InvalidOperationException(message);
}

static void ExpectInvalidOperationContaining(
    Action action,
    string expectedMessage,
    string failureMessage)
{
    try
    {
        action();
    }
    catch (InvalidOperationException exception)
        when (exception.Message.Contains(expectedMessage, StringComparison.Ordinal))
    {
        return;
    }

    throw new InvalidOperationException(failureMessage);
}

static async Task ExpectInvalidDataAsync(
    Func<Task> action,
    string message)
{
    try
    {
        await action();
    }
    catch (InvalidDataException)
    {
        return;
    }

    throw new InvalidOperationException(message);
}

static void ExpectInvalidData(Action action, string message)
{
    try
    {
        action();
    }
    catch (InvalidDataException)
    {
        return;
    }

    throw new InvalidOperationException(message);
}

static async Task ExpectJsonExceptionAsync(
    Func<Task> action,
    string message)
{
    try
    {
        await action();
    }
    catch (JsonException)
    {
        return;
    }

    throw new InvalidOperationException(message);
}
