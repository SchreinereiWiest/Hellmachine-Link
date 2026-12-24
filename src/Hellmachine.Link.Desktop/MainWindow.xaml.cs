using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Hellmachine.Link.Desktop;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel viewModel;
    private readonly CancellationToken cancellationToken;
    private readonly DispatcherTimer timer;
    private bool agentBusy;
    private bool userSettingsBusy;

    internal MainWindow(MainWindowViewModel viewModel, CancellationToken cancellationToken)
    {
        this.viewModel = viewModel;
        this.cancellationToken = cancellationToken;

        InitializeComponent();
        DataContext = viewModel;
        timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(viewModel.RefreshSeconds) };
        timer.Tick += Refresh;
        Loaded += Refresh;
        Closed += (_, _) => timer.Stop();
        timer.Start();
    }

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
