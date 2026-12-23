using System.IO;
using System.Windows;
using Microsoft.Win32;
using Aegis.Core.Apps;
using Aegis.Core.Configuration;
using Aegis.Core.Execution;
using Aegis.Core.Hardware;
using Aegis.Core.Maintenance;
using Aegis.Core.Models;
using Aegis.Core.Profiles;

namespace Aegis.App;

public partial class MainWindow : Window
{
    private readonly TweakExecutionService _tweakService = new();
    private readonly WingetInstallQueue _installQueue = new();
    private readonly HardwareDetectionService _hardwareService = new();
    private readonly MaintenanceService _maintenanceService = new();
    private readonly TweakCatalog _tweakCatalog;
    private readonly AppCatalog _appCatalog;
    private readonly ProfileCatalog _profileCatalog;
    private readonly HashSet<string> _tweakIds;
    private readonly HashSet<string> _appIds;
    private readonly HashSet<string> _profileIds;
    private SystemSpecs? _systemSpecs;
    private CancellationTokenSource? _operationCancellation;
    private bool _closeWhenIdle;

    public MainWindow()
    {
        InitializeComponent();
        var dataDirectory = Path.Combine(AppContext.BaseDirectory, "Data");
        _tweakCatalog = TweakExecutionService.LoadCatalog(
            Path.Combine(dataDirectory, "tweaks.json"));
        _appCatalog = AppCatalogService.Load(
            Path.Combine(dataDirectory, "apps.json"));
        _tweakIds = _tweakCatalog.Tweaks
            .Select(tweak => tweak.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        _appIds = _appCatalog.Apps
            .Select(app => app.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        _profileCatalog = ProfileCatalogService.Load(
            Path.Combine(dataDirectory, "profiles.json"),
            _tweakIds);
        _profileIds = _profileCatalog.Profiles
            .Select(profile => profile.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        TweakList.ItemsSource = _tweakCatalog.Tweaks;
        AppList.ItemsSource = _appCatalog.Apps;
        ProfilePicker.ItemsSource = _profileCatalog.Profiles;
        ProfilePicker.SelectedIndex = 0;
        WriteLog("INFO", $"Loaded {_tweakCatalog.Tweaks.Count} reversible tweaks, " +
                         $"{_profileCatalog.Profiles.Count} profiles, and " +
                         $"{_appCatalog.Apps.Count} Winget apps.");
        Loaded += Window_Loaded;
        Closing += MainWindow_Closing;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await RefreshHardwareAsync();
    }

    private async void RefreshHardware_Click(object sender, RoutedEventArgs e)
    {
        await RefreshHardwareAsync();
    }

    private void Profile_SelectionChanged(
        object sender,
        System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (ProfilePicker.SelectedItem is ProfileDefinition profile)
        {
            ProfileDescription.Text = profile.Description;
        }
    }

    private async void ApplyProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilePicker.SelectedItem is not ProfileDefinition profile)
        {
            WriteLog("ERROR", "Select a profile first.");
            return;
        }

        if (profile.WarnOnBattery &&
            (_systemSpecs is null || _systemSpecs.HasBattery) &&
            MessageBox.Show(
                this,
                _systemSpecs?.HasBattery == true
                    ? "This profile includes gaming settings that may reduce battery life. A battery-powered system was detected. Review the selected changes before continuing."
                    : "Aegis could not verify whether this is a battery-powered device. Review this profile's changes carefully before continuing.",
                "Laptop safety warning",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning) != MessageBoxResult.OK)
        {
            return;
        }

        var tweaks = _tweakCatalog.Tweaks
            .Where(tweak => profile.TweakIds.Contains(
                tweak.Id, StringComparer.OrdinalIgnoreCase))
            .ToArray();
        TweakList.SelectedItems.Clear();
        foreach (var tweak in tweaks)
        {
            TweakList.SelectedItems.Add(tweak);
        }

        await RunTweaksAsync(
            tweaks,
            TweakOperation.Apply,
            previewOnly: DryRunToggle.IsChecked == true);
    }

    private async void PreviewTweaks_Click(object sender, RoutedEventArgs e)
    {
        await RunTweaksAsync(SelectedTweaks(), TweakOperation.Apply, previewOnly: true);
    }

    private async void ApplyTweaks_Click(object sender, RoutedEventArgs e)
    {
        await RunTweaksAsync(
            SelectedTweaks(),
            TweakOperation.Apply,
            previewOnly: DryRunToggle.IsChecked == true);
    }

    private async void RevertTweaks_Click(object sender, RoutedEventArgs e)
    {
        await RunTweaksAsync(
            SelectedTweaks(),
            TweakOperation.Revert,
            previewOnly: DryRunToggle.IsChecked == true);
    }

    private async Task RunTweaksAsync(
        IReadOnlyList<TweakDefinition> tweaks,
        TweakOperation operation,
        bool previewOnly = false)
    {
        if (tweaks.Count == 0)
        {
            WriteLog("ERROR", "Select at least one tweak.");
            return;
        }

        if (previewOnly)
        {
            WriteLog(
                "INFO",
                $"Previewing {operation} for {tweaks.Count} tweak(s). No commands were run.");
            foreach (var command in _tweakService.PreviewBatchCommands(tweaks, operation))
            {
                WriteLog("PREVIEW", command);
            }

            return;
        }

        SetBusy(true);
        var cancellationToken = _operationCancellation!.Token;
        try
        {
            StatusText.Text = $"{operation} {tweaks.Count} tweak(s)…";
            await _tweakService.ExecuteBatchAsync(
                tweaks,
                operation,
                NewLogProgress(),
                cancellationToken);
            WriteLog("INFO", $"{operation} completed for {tweaks.Count} tweak(s).");
            StatusText.Text = $"{operation} completed";
        }
        catch (Exception exception)
        {
            if (exception is OperationCanceledException)
            {
                WriteLog("INFO", "Operation cancelled.");
                StatusText.Text = "Cancelled";
            }
            else
            {
                WriteFailure(exception);
                StatusText.Text = "Operation stopped";
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void InstallApps_Click(object sender, RoutedEventArgs e)
    {
        var selectedApps = _appCatalog.Apps.Where(app => app.IsSelected).ToArray();
        if (selectedApps.Length == 0)
        {
            WriteLog("ERROR", "Select at least one application.");
            return;
        }

        if (DryRunToggle.IsChecked == true)
        {
            WriteLog("INFO", $"Previewing {selectedApps.Length} Winget installs. No packages were installed.");
            foreach (var app in selectedApps)
            {
                WriteLog("PREVIEW",
                    $"winget.exe install --id {app.WingetId} --exact --source winget " +
                    "--silent --accept-package-agreements --accept-source-agreements --disable-interactivity");
            }

            return;
        }

        SetBusy(true);
        var cancellationToken = _operationCancellation!.Token;
        AppProgressBar.IsIndeterminate = true;
        AppQueueStatus.Text = $"Installing 0/{selectedApps.Length}";
        try
        {
            var queueProgress = new Progress<AppPackageProgress>(update =>
            {
                WriteLog(update.Succeeded ? "INFO" : "ERROR", update.Message);
                AppQueueStatus.Text =
                    $"{update.Completed}/{update.Total} complete · {update.CurrentApp}";
                AppProgressBar.IsIndeterminate = false;
                AppProgressBar.Maximum = update.Total;
                AppProgressBar.Value = update.Completed;
            });
            var results = await _installQueue.InstallAsync(
                selectedApps,
                maxConcurrency: 2,
                progress: NewLogProgress(),
                statusProgress: queueProgress,
                cancellationToken: cancellationToken);
            var succeeded = results.Count(result => result.Succeeded);
            AppQueueStatus.Text = $"Finished: {succeeded}/{results.Count} installed";
            if (results.Any(result => !result.Succeeded))
            {
                MessageBox.Show(
                    this,
                    string.Join(Environment.NewLine, results
                        .Where(result => !result.Succeeded)
                        .Select(result => result.Error)),
                    "Some applications could not be installed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        catch (Exception exception)
        {
            if (exception is OperationCanceledException)
            {
                WriteLog("INFO", "Application install queue cancelled.");
                AppQueueStatus.Text = "Queue cancelled";
            }
            else
            {
                WriteFailure(exception);
                AppQueueStatus.Text = "Queue stopped";
            }
        }
        finally
        {
            AppProgressBar.IsIndeterminate = false;
            SetBusy(false);
        }
    }

    private async void UninstallApps_Click(object sender, RoutedEventArgs e)
    {
        var selectedApps = _appCatalog.Apps.Where(app => app.IsSelected).ToArray();
        if (selectedApps.Length == 0)
        {
            WriteLog("ERROR", "Select at least one application.");
            return;
        }

        if (DryRunToggle.IsChecked == true)
        {
            WriteLog("INFO", $"Previewing {selectedApps.Length} Winget uninstalls. No packages were removed.");
            foreach (var app in selectedApps)
            {
                WriteLog("PREVIEW",
                    $"winget.exe uninstall --id {app.WingetId} --exact --source winget " +
                    "--silent --disable-interactivity");
            }

            return;
        }

        if (MessageBox.Show(
                this,
                $"Uninstall {selectedApps.Length} selected package(s)?",
                "Confirm package removal",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning) != MessageBoxResult.OK)
        {
            return;
        }

        SetBusy(true);
        var cancellationToken = _operationCancellation!.Token;
        AppProgressBar.IsIndeterminate = true;
        AppQueueStatus.Text = $"Removing 0/{selectedApps.Length}";
        try
        {
            var queueProgress = new Progress<AppPackageProgress>(update =>
            {
                WriteLog(update.Succeeded ? "INFO" : "ERROR", update.Message);
                AppQueueStatus.Text =
                    $"{update.Completed}/{update.Total} complete · {update.CurrentApp}";
                AppProgressBar.IsIndeterminate = false;
                AppProgressBar.Maximum = update.Total;
                AppProgressBar.Value = update.Completed;
            });
            var results = await _installQueue.UninstallAsync(
                selectedApps,
                maxConcurrency: 2,
                progress: NewLogProgress(),
                statusProgress: queueProgress,
                cancellationToken: cancellationToken);
            var succeeded = results.Count(result => result.Succeeded);
            AppQueueStatus.Text = $"Finished: {succeeded}/{results.Count} removed";
            if (results.Any(result => !result.Succeeded))
            {
                MessageBox.Show(
                    this,
                    string.Join(Environment.NewLine, results
                        .Where(result => !result.Succeeded)
                        .Select(result => result.Error)),
                    "Some applications could not be uninstalled",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        catch (OperationCanceledException)
        {
            WriteLog("INFO", "Application uninstall queue cancelled.");
            AppQueueStatus.Text = "Queue cancelled";
        }
        catch (Exception exception)
        {
            WriteFailure(exception);
            AppQueueStatus.Text = "Queue stopped";
        }
        finally
        {
            AppProgressBar.IsIndeterminate = false;
            SetBusy(false);
        }
    }

    private async void UpgradeApps_Click(object sender, RoutedEventArgs e)
    {
        const string command =
            "winget.exe upgrade --all --silent --accept-package-agreements " +
            "--accept-source-agreements --disable-interactivity";
        if (DryRunToggle.IsChecked == true)
        {
            WriteLog("INFO", "Previewing upgrade of all Winget-managed applications.");
            WriteLog("PREVIEW", command);
            return;
        }

        if (MessageBox.Show(
                this,
                "Upgrade all applications that Winget can identify. This applies updates to packages beyond the current selection.",
                "Confirm upgrade all",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning) != MessageBoxResult.OK)
        {
            return;
        }

        SetBusy(true);
        var cancellationToken = _operationCancellation!.Token;
        AppProgressBar.IsIndeterminate = true;
        AppQueueStatus.Text = "Upgrading installed packages…";
        try
        {
            await _installQueue.UpgradeAllAsync(
                NewLogProgress(),
                cancellationToken);
            WriteLog("INFO", "Winget upgrade --all completed.");
            AppQueueStatus.Text = "Upgrade completed";
        }
        catch (OperationCanceledException)
        {
            WriteLog("INFO", "Winget upgrade cancelled.");
            AppQueueStatus.Text = "Upgrade cancelled";
        }
        catch (Exception exception)
        {
            WriteFailure(exception);
            AppQueueStatus.Text = "Upgrade failed";
        }
        finally
        {
            AppProgressBar.IsIndeterminate = false;
            SetBusy(false);
        }
    }

    private async void DismRepair_Click(object sender, RoutedEventArgs e)
    {
        await RunMaintenanceAsync(MaintenanceAction.DismRestoreHealth);
    }

    private async void FullRepair_Click(object sender, RoutedEventArgs e)
    {
        await RunMaintenanceAsync(MaintenanceAction.FullSystemRepair);
    }

    private async void ChkdskScan_Click(object sender, RoutedEventArgs e)
    {
        await RunMaintenanceAsync(MaintenanceAction.ChkdskOnlineScan);
    }

    private async void SfcScan_Click(object sender, RoutedEventArgs e)
    {
        await RunMaintenanceAsync(MaintenanceAction.SfcScan);
    }

    private async void FlushDns_Click(object sender, RoutedEventArgs e)
    {
        await RunMaintenanceAsync(MaintenanceAction.FlushDns);
    }

    private async void ResetUpdateCache_Click(object sender, RoutedEventArgs e)
    {
        await RunMaintenanceAsync(MaintenanceAction.ResetWindowsUpdateCache);
    }

    private async void RestoreUpdateCache_Click(object sender, RoutedEventArgs e)
    {
        await RunMaintenanceAsync(MaintenanceAction.RestoreWindowsUpdateCache);
    }

    private async void BackupDrivers_Click(object sender, RoutedEventArgs e)
    {
        await RunMaintenanceAsync(MaintenanceAction.BackupDrivers);
    }

    private async Task RunMaintenanceAsync(MaintenanceAction action)
    {
        var preview = _maintenanceService.Preview(action);
        if (DryRunToggle.IsChecked == true)
        {
            WriteLog("INFO", $"Previewing {action}. No commands were run.");
            foreach (var command in preview)
            {
                WriteLog("PREVIEW", command);
            }

            return;
        }

        if ((action is MaintenanceAction.ResetWindowsUpdateCache or
             MaintenanceAction.RestoreWindowsUpdateCache) &&
            MessageBox.Show(
                this,
                action == MaintenanceAction.ResetWindowsUpdateCache
                    ? "Aegis will stop Windows Update services and rename their cache folders to timestamped backups. Windows will rebuild fresh cache folders. Continue?"
                    : "Aegis will stop Windows Update services, restore the latest preserved cache backup, and preserve the current cache folders as AegisFresh backups. Continue?",
                action == MaintenanceAction.ResetWindowsUpdateCache
                    ? "Reset Windows Update cache"
                    : "Undo Windows Update cache reset",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning) != MessageBoxResult.OK)
        {
            return;
        }

        SetBusy(true);
        var cancellationToken = _operationCancellation!.Token;
        StatusText.Text = $"Running {action}…";
        try
        {
            await _maintenanceService.RunAsync(
                action,
                NewLogProgress(),
                cancellationToken);
            WriteLog("INFO", $"{action} completed.");
            StatusText.Text = $"{action} completed";
        }
        catch (Exception exception)
        {
            if (exception is OperationCanceledException)
            {
                WriteLog("INFO", $"{action} cancelled.");
                StatusText.Text = "Cancelled";
            }
            else
            {
                WriteFailure(exception);
                StatusText.Text = $"{action} stopped";
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void ExportConfiguration_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Filter = "Aegis configuration (*.json)|*.json",
            FileName = "aegis-config.json",
            DefaultExt = ".json",
            AddExtension = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var configuration = new AegisConfiguration
            {
                ProfileId = (ProfilePicker.SelectedItem as ProfileDefinition)?.Id,
                TweakIds = SelectedTweaks().Select(tweak => tweak.Id).ToArray(),
                AppIds = _appCatalog.Apps
                    .Where(app => app.IsSelected)
                    .Select(app => app.Id)
                    .ToArray()
            };
            await AegisConfigurationService.ExportAsync(
                dialog.FileName,
                configuration,
                _tweakIds,
                _appIds,
                _profileIds);
            WriteLog("INFO", $"Configuration exported to {dialog.FileName}.");
        }
        catch (Exception exception)
        {
            WriteFailure(exception);
        }
    }

    private async void ImportConfiguration_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Aegis configuration (*.json)|*.json",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var configuration = await AegisConfigurationService.ImportAsync(
                dialog.FileName,
                _tweakIds,
                _appIds,
                _profileIds);

            ProfilePicker.SelectedValue = configuration.ProfileId;
            TweakList.SelectedItems.Clear();
            foreach (var tweak in _tweakCatalog.Tweaks.Where(
                         tweak => configuration.TweakIds.Contains(
                             tweak.Id, StringComparer.OrdinalIgnoreCase)))
            {
                TweakList.SelectedItems.Add(tweak);
            }

            foreach (var app in _appCatalog.Apps)
            {
                app.IsSelected = configuration.AppIds.Contains(
                    app.Id, StringComparer.OrdinalIgnoreCase);
            }

            AppList.Items.Refresh();
            WriteLog("INFO", "Configuration imported. Review selections; no system changes were applied.");
        }
        catch (Exception exception)
        {
            WriteFailure(exception);
        }
    }

    private async Task RefreshHardwareAsync()
    {
        SetBusy(true);
        var cancellationToken = _operationCancellation!.Token;
        StatusText.Text = "Detecting hardware…";
        try
        {
            _systemSpecs = await _hardwareService.DetectAsync(
                NewLogProgress(),
                cancellationToken);
            DeviceTypeText.Text = _systemSpecs.DeviceType;
            ModelText.Text = _systemSpecs.ComputerModel;
            OperatingSystemText.Text =
                $"{_systemSpecs.OperatingSystem} · build {_systemSpecs.BuildNumber}";
            MemoryText.Text = $"Memory: {_systemSpecs.TotalMemoryGiB:0.0} GiB";
            GpuText.Text = _systemSpecs.Gpus.Count > 0
                ? string.Join(Environment.NewLine, _systemSpecs.Gpus)
                : "No graphics device reported.";
            StorageText.Text = _systemSpecs.StorageDevices.Count > 0
                ? string.Join(Environment.NewLine, _systemSpecs.StorageDevices)
                : "Storage media type unavailable from Windows.";
            StatusText.Text = "Hardware detected";
            WriteLog("INFO", $"Detected {_systemSpecs.DeviceType}, build {_systemSpecs.BuildNumber}, " +
                             $"{_systemSpecs.TotalMemoryGiB:0.0} GiB RAM.");
        }
        catch (Exception exception)
        {
            WriteFailure(exception);
            StatusText.Text = "Hardware detection unavailable";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private IReadOnlyList<TweakDefinition> SelectedTweaks() =>
        TweakList.SelectedItems
            .Cast<TweakDefinition>()
            .ToArray();

    private Progress<ExecutionLogEntry> NewLogProgress() =>
        new(entry => WriteLog(
            entry.Level.ToString().ToUpperInvariant(),
            entry.Message));

    private void SetBusy(bool isBusy)
    {
        if (isBusy)
        {
            _operationCancellation?.Dispose();
            _operationCancellation = new CancellationTokenSource();
        }

        MainTabs.IsEnabled = !isBusy;
        ProfilePicker.IsEnabled = !isBusy;
        ApplyProfileButton.IsEnabled = !isBusy;
        DryRunToggle.IsEnabled = !isBusy;
        CancelOperationButton.Visibility = isBusy
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (isBusy)
        {
            StatusText.Text = "Working…";
        }
        else
        {
            _operationCancellation?.Dispose();
            _operationCancellation = null;
            if (_closeWhenIdle)
            {
                _closeWhenIdle = false;
                Dispatcher.BeginInvoke(new Action(Close));
            }
        }
    }

    private void CancelOperation_Click(object sender, RoutedEventArgs e)
    {
        _operationCancellation?.Cancel();
        StatusText.Text = "Cancelling…";
    }

    private void MainWindow_Closing(
        object? sender,
        System.ComponentModel.CancelEventArgs e)
    {
        if (_operationCancellation is null)
        {
            return;
        }

        e.Cancel = true;
        _closeWhenIdle = true;
        _operationCancellation.Cancel();
        StatusText.Text = "Cancelling before closing…";
    }

    private void WriteFailure(Exception exception)
    {
        WriteLog("ERROR", exception.Message);
        MessageBox.Show(
            this,
            exception.Message,
            "Aegis operation failed",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    private void WriteLog(string level, string message)
    {
        LogText.AppendText(
            $"[{DateTimeOffset.Now:HH:mm:ss}] [{level}] {message}{Environment.NewLine}");
        if (LogText.Text.Length > 60000)
        {
            var firstNewLine = LogText.Text.IndexOf('\n', 20000);
            if (firstNewLine >= 0)
            {
                LogText.Text = LogText.Text[(firstNewLine + 1)..];
            }
        }

        LogText.ScrollToEnd();
    }
}
