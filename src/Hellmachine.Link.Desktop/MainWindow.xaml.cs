using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Hellmachine.Link.Core.Workspaces;
using Hellmachine.Link.Desktop.Workspaces;

namespace Hellmachine.Link.Desktop;

internal enum DashboardPage { Overview, Workspaces, Compute, Network, Power, Settings }

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel viewModel;
    private readonly CancellationToken cancellationToken;
    private readonly DispatcherTimer timer;
    private bool agentBusy;
    private bool userSettingsBusy;
    private bool refreshingWorkspace;

    internal MainWindow(MainWindowViewModel viewModel, CancellationToken cancellationToken)
    {
        this.viewModel = viewModel;
        this.cancellationToken = cancellationToken;

        InitializeComponent();
        DataContext = viewModel;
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

    private void NavigationChanged(object sender, SelectionChangedEventArgs e)
    {
        var index = Navigation.SelectedIndex;
        UIElement[] pages = [OverviewPage, WorkspacesPage, ComputePage, NetworkPage, PowerPage, SettingsPage];
        for (var i = 0; i < pages.Length; i++)
        {
            pages[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void WorkspaceChanged(object? sender, EventArgs e)
    {
        refreshingWorkspace = true;
        WorkspaceSelector.ItemsSource = viewModel.Workspaces.Settings.Workspaces;
        WorkspaceSelector.SelectedItem = viewModel.Workspaces.Active;
        refreshingWorkspace = false;
        viewModel.RefreshWorkspaceLabel();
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
