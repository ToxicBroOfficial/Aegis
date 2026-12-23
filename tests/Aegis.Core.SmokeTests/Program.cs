using Aegis.Core.Execution;

var repositoryRoot = Path.GetFullPath(
    Path.Combine(AppContext.BaseDirectory, "../../../../.."));
var catalogPath = Path.Combine(
    repositoryRoot, "src", "Aegis.Core", "Data", "tweaks.json");
var catalog = TweakExecutionService.LoadCatalog(catalogPath);
if (catalog.Tweaks.Count != 5)
{
    throw new InvalidOperationException(
        $"Expected five starter tweaks, found {catalog.Tweaks.Count}.");
}

var service = new TweakExecutionService();
foreach (var tweak in catalog.Tweaks)
{
    var plan = service.PreviewCommands(tweak, TweakOperation.Apply);
    var restorePointIndex = FindIndex(plan, "Checkpoint-Computer ");
    var backupIndex = FindIndex(plan, "reg.exe export ");
    var mutationIndex = FindIndex(plan, "Set-ItemProperty ");
    if (restorePointIndex < 0 ||
        backupIndex <= restorePointIndex ||
        mutationIndex <= backupIndex)
    {
        throw new InvalidOperationException(
            $"The safety steps are missing or out of order for '{tweak.Id}'.");
    }

    var revertPlan = service.PreviewCommands(tweak, TweakOperation.Revert);
    if (!revertPlan.Any(line => line == tweak.RevertCommands[0]))
    {
        throw new InvalidOperationException(
            $"The explicit revert command is missing for '{tweak.Id}'.");
    }
}

var unsafeTweak = catalog.Tweaks[0] with
{
    ApplyCommands = ["Remove-Item -Path 'HKCU:\\Software\\*' -Recurse"]
};
try
{
    service.PreviewCommands(unsafeTweak, TweakOperation.Apply);
    throw new InvalidOperationException("An arbitrary PowerShell command was accepted.");
}
catch (InvalidOperationException exception)
    when (exception.Message.Contains("supported registry-command format", StringComparison.Ordinal))
{
}

Console.WriteLine("Aegis core smoke tests passed.");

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
