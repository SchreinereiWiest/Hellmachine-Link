using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Hellmachine.Link.Core.Workspaces;
using Hellmachine.Link.Core.Computing;
using Hellmachine.Link.Core.Diagnostics;
using Hellmachine.Link.Core.Settings;
using Hellmachine.Link.Desktop.Monitoring;
using Hellmachine.Link.Desktop.Computing;
using Hellmachine.Link.Desktop.Workspaces;
using Microsoft.Win32;

namespace Hellmachine.Link.Desktop;

internal enum DashboardPage { Overview, Workspaces, Compute, Network, Power, Settings, Logs }

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel viewModel;
    private readonly CancellationToken cancellationToken;
    private readonly DispatcherTimer timer;
    private bool agentBusy;
    private bool userSettingsBusy;
    private bool refreshingWorkspace;
    private bool sharesBusy;
    private bool logsBusy;
    private bool computeBusy;
    private IReadOnlyList<DiagnosticEntry> logEntries = [];
    private DiagnosticEntry[] filteredEntries = [];

    internal MainWindow(MainWindowViewModel viewModel, CancellationToken cancellationToken)
    {
        this.viewModel = viewModel;
        this.cancellationToken = cancellationToken;

        InitializeComponent();
        DataContext = viewModel;
        ComputeControlPicker.ItemsSource = ComputePresentation.Controls;
        DemoPicker.ItemsSource = ComputePresentation.Demonstrations;
        DemoPicker.SelectedIndex = 0;
        LevelFilter.SelectedIndex = 0;
        ComponentFilter.SelectedIndex = 0;
        TimeFilter.SelectedIndex = 0;
        Navigation.SelectedIndex = (int)DashboardPage.Overview;
        viewModel.Workspaces.Changed += WorkspaceChanged;
        WorkspaceChanged(null, EventArgs.Empty);
        timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(viewModel.RefreshSeconds) };
        timer.Tick += Refresh;
        Loaded += Refresh;
        Closed += (_, _) =>
        {
            timer.Stop();
            viewModel.Workspaces.Changed -= WorkspaceChanged;
        };
        timer.Start();
    }

    internal void ShowPage(DashboardPage page)
    {
        Navigation.SelectedIndex = (int)page;
        Show();
        if (WindowState == WindowState.Minimized) { WindowState = WindowState.Normal; }
        Activate();
    }

    private async void NavigationChanged(object sender, SelectionChangedEventArgs e)
    {
        var index = Navigation.SelectedIndex;
        UIElement[] pages = [OverviewPage, WorkspacesPage, ComputePage, NetworkPage, PowerPage, SettingsPage, LogsPage];
        for (var i = 0; i < pages.Length; i++)
        {
            pages[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        }

        if (index == (int)DashboardPage.Logs) { await RefreshLogEntriesAsync(); }
    }

    private async void WorkspaceChanged(object? sender, EventArgs e)
    {
        refreshingWorkspace = true;
        WorkspaceSelector.ItemsSource = viewModel.Workspaces.Settings.Workspaces;
        WorkspaceSelector.SelectedItem = viewModel.Workspaces.Active;
        refreshingWorkspace = false;
        viewModel.RefreshWorkspaceLabel();
        if (sender is null || cancellationToken.IsCancellationRequested) { return; }
        try { await viewModel.ReportWorkspaceAsync(cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private async void SelectWorkspace(object sender, SelectionChangedEventArgs e)
    {
        if (refreshingWorkspace || WorkspaceSelector.SelectedItem is not Workspace profile ||
            profile.Id == viewModel.Workspaces.Active.Id) { return; }
        try
        {
            if (!await viewModel.Workspaces.SelectAsync(profile.Id, cancellationToken))
            {
                WorkspaceChanged(null, EventArgs.Empty);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private void EditWorkspaces(object sender, RoutedEventArgs e) =>
        new WorkspaceEditor(viewModel.Workspaces, cancellationToken) { Owner = this }.ShowDialog();

    private async void Refresh(object? sender, EventArgs e) => await RunAsync(viewModel.RefreshAsync);

    private void EditMonitoring(object sender, RoutedEventArgs e)
    {
        if (viewModel.EditableMonitoring is { } settings)
        {
            new MonitoringEditor(viewModel, settings, cancellationToken) { Owner = this }.ShowDialog();
        }
    }

    private void EditCompute(object sender, RoutedEventArgs e)
    {
        if (viewModel.EditableCompute is { } config)
        {
            new ComputeEditor(viewModel, config, cancellationToken) { Owner = this }.ShowDialog();
        }
    }

    private async void SetComputeControl(object sender, RoutedEventArgs e)
    {
        if (ComputeControlPicker.SelectedValue is ComputeControl control)
        {
            await RunComputeActionAsync(token => viewModel.SetComputeControlAsync(control, token), "Betriebsmodus gespeichert.");
        }
    }

    private async void StartDemo(object sender, RoutedEventArgs e)
    {
        if (DemoPicker.SelectedValue is JobKind job)
        {
            await RunComputeActionAsync(token => viewModel.RequestDemoAsync(job, null, token),
                "Demo für den nächsten Mock-Heartbeat vorgemerkt.");
        }
    }

    private async void CancelDemo(object sender, RoutedEventArgs e)
    {
        if (Jobs.SelectedItem is JobRow { CanCancel: true } job)
        {
            await RunComputeActionAsync(token => viewModel.RequestDemoAsync(null, job.Id, token),
                "Kontrollierter Abbruch beim Mock vorgemerkt.");
        }
        else { ComputeActionStatus.Text = "Einen aktiven Demo-Job auswählen."; }
    }

    private async Task RunComputeActionAsync(Func<CancellationToken, Task<bool>> action, string success)
    {
        if (computeBusy || cancellationToken.IsCancellationRequested) { return; }
        computeBusy = true;
        try
        {
            ComputeActionStatus.Text = await action(cancellationToken) ? success :
                "Aktion nicht angenommen. Agent-Status und Berechtigungen prüfen.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        finally { computeBusy = false; }
    }

    private async void CheckShares(object sender, RoutedEventArgs e)
    {
        if (sharesBusy || cancellationToken.IsCancellationRequested) { return; }
        sharesBusy = true;
        ShareStatus.Text = "Prüfe SMB im Kontext dieses Desktops …";
        try
        {
            await viewModel.CheckSharesAsync(cancellationToken);
            ShareStatus.Text = "Benutzerstatus mit Zeitpunkt aktualisiert.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        finally { sharesBusy = false; }
    }

    private async void SavePollInterval(object sender, RoutedEventArgs e)
    {
        if (userSettingsBusy) { return; }
        if (!int.TryParse(RefreshPeriod.Text, CultureInfo.CurrentCulture, out var seconds) || seconds is < 2 or > 60)
        {
            IntervalStatus.Text = "Ein Intervall von 2 bis 60 Sekunden eingeben.";
            return;
        }

        userSettingsBusy = true;
        try
        {
            await viewModel.SaveRefreshIntervalAsync(seconds, cancellationToken);
            timer.Interval = TimeSpan.FromSeconds(viewModel.RefreshSeconds);
            IntervalStatus.Text = "";
            RefreshPeriod.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        finally { userSettingsBusy = false; }
    }

    private async void RefreshLogs(object sender, RoutedEventArgs e) => await RefreshLogEntriesAsync();

    private async Task RefreshLogEntriesAsync()
    {
        if (logsBusy || cancellationToken.IsCancellationRequested) { return; }
        logsBusy = true;
        try
        {
            logEntries = await viewModel.ReadDiagnosticsAsync(cancellationToken);
            ApplyLogFilter();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        finally { logsBusy = false; }
    }

    private void FilterChanged(object sender, SelectionChangedEventArgs e) => ApplyLogFilter();

    private void ApplyLogFilter()
    {
        var level = LevelFilter.SelectedIndex;
        var component = ComponentFilter.SelectedIndex;
        var earliest = TimeFilter.SelectedIndex switch
        {
            0 => DateTimeOffset.UtcNow.AddDays(-1),
            1 => DateTimeOffset.UtcNow.AddHours(-1),
            _ => DateTimeOffset.MinValue,
        };
        filteredEntries = logEntries.Where(entry => entry.Utc >= earliest &&
            (level <= 0 || (int)entry.Level == level - 1) &&
            (component <= 0 || (int)entry.Component == component - 1)).ToArray();
        Entries.ItemsSource = filteredEntries;
        ExportLogsButton.IsEnabled = filteredEntries.Length > 0;
        LogStatus.Text = filteredEntries.Length > 0 ? $"{filteredEntries.Length} Ereignisse" : "Keine Ereignisse für diesen Filter.";
    }

    private async void ExportLogs(object sender, RoutedEventArgs e)
    {
        if (filteredEntries.Length == 0) { return; }
        var dialog = new SaveFileDialog { Filter = "JSON-Datei (*.json)|*.json", FileName = "hellmachine-diagnose.json", AddExtension = true };
        if (dialog.ShowDialog(this) != true) { return; }
        try
        {
            await AtomicFile.WriteAsync(dialog.FileName, DiagnosticExport.Serialize(filteredEntries), cancellationToken);
            LogStatus.Text = "Diagnoseereignisse exportiert.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogStatus.Text = "Die Diagnose konnte nicht exportiert werden.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private async void SaveAutostart(object sender, RoutedEventArgs e)
    {
        var checkBox = (CheckBox)sender;
        if (userSettingsBusy)
        {
            checkBox.GetBindingExpression(CheckBox.IsCheckedProperty)?.UpdateTarget();
            return;
        }

        userSettingsBusy = true;
        try
        {
            await viewModel.SaveAutostartAsync(checkBox.IsChecked == true, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The desktop is shutting down.
        }
        finally
        {
            userSettingsBusy = false;
            checkBox.GetBindingExpression(CheckBox.IsCheckedProperty)?.UpdateTarget();
        }
    }

    private async void SaveMachinePolicy(object sender, RoutedEventArgs e)
    {
        var checkBox = (CheckBox)sender;
        var enabled = checkBox.IsChecked == true;
        await RunAsync(token => viewModel.SaveMachinePolicyAsync(enabled, token));
        checkBox.GetBindingExpression(CheckBox.IsCheckedProperty)?.UpdateTarget();
    }

    private void HideToTray(object sender, RoutedEventArgs e) => Hide();

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (agentBusy || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        agentBusy = true;
        try
        {
            await action(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The desktop is shutting down.
        }
        finally
        {
            agentBusy = false;
        }
    }
}
