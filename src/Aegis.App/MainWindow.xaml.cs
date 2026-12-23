using System.IO;
using System.Windows;
using Aegis.Core.Execution;
using Aegis.Core.Models;

namespace Aegis.App;

public partial class MainWindow : Window
{
    private readonly TweakExecutionService _executionService = new();
    private readonly TweakCatalog _catalog;

    public MainWindow()
    {
        InitializeComponent();
        var catalogPath = Path.Combine(
            AppContext.BaseDirectory, "Data", "tweaks.json");
        _catalog = TweakExecutionService.LoadCatalog(catalogPath);
        TweakPicker.ItemsSource = _catalog.Tweaks;
        TweakPicker.SelectedIndex = 0;
        WriteLog("INFO", $"Loaded {_catalog.Tweaks.Count} allow-listed tweaks.");
    }

    private async void Preview_Click(object sender, RoutedEventArgs e)
    {
        await RunOrPreviewAsync(TweakOperation.Apply, previewOnly: true);
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        await RunOrPreviewAsync(
            TweakOperation.Apply,
            previewOnly: DryRunToggle.IsChecked == true);
    }

    private async void Revert_Click(object sender, RoutedEventArgs e)
    {
        await RunOrPreviewAsync(
            TweakOperation.Revert,
            previewOnly: DryRunToggle.IsChecked == true);
    }

    private async Task RunOrPreviewAsync(
        TweakOperation operation,
        bool previewOnly)
    {
        if (TweakPicker.SelectedItem is not TweakDefinition tweak)
        {
            WriteLog("ERROR", "Select a tweak before continuing.");
            return;
        }

        if (previewOnly)
        {
            WriteLog("INFO", $"Previewing {operation} for '{tweak.Name}'. No commands were run.");
            foreach (var command in _executionService.PreviewCommands(tweak, operation))
            {
                WriteLog("PREVIEW", command);
            }

            return;
        }

        SetBusy(true);
        var progress = new Progress<ExecutionLogEntry>(entry =>
            WriteLog(entry.Level.ToString().ToUpperInvariant(), entry.Message));
        try
        {
            await _executionService.ExecuteAsync(tweak, operation, progress);
            WriteLog("INFO", $"{operation} completed for '{tweak.Name}'.");
            StatusText.Text = "Completed";
        }
        catch (Exception exception)
        {
            WriteLog("ERROR", exception.Message);
            MessageBox.Show(
                this,
                exception.Message,
                "Aegis could not complete the operation",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            StatusText.Text = "Operation stopped";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool isBusy)
    {
        ApplyButton.IsEnabled = !isBusy;
        RevertButton.IsEnabled = !isBusy;
        PreviewButton.IsEnabled = !isBusy;
        TweakPicker.IsEnabled = !isBusy;
        StatusText.Text = isBusy ? "Working…" : "Ready";
    }

    private void WriteLog(string level, string message)
    {
        LogText.AppendText($"[{DateTimeOffset.Now:HH:mm:ss}] [{level}] {message}{Environment.NewLine}");
        LogText.ScrollToEnd();
    }
}
