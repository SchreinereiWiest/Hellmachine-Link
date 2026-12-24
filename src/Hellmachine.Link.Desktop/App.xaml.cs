using System.Windows;
using Hellmachine.Link.Core.Diagnostics;
using Hellmachine.Link.Integrations;
using Hellmachine.Link.Windows;

namespace Hellmachine.Link.Desktop;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var statusReader = new LocalStatusReader(new SimulatedWindowsSessionProbe(), new SimulatedNetworkProbe());
        using var shutdown = new CancellationTokenSource();
        var cancellationToken = shutdown.Token;
        Exit += CancelStartup;

        try
        {
            var status = await statusReader.ReadAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            var window = new MainWindow(new MainWindowViewModel(status));
            MainWindow = window;
            window.Show();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // WPF is already shutting down.
        }
        finally
        {
            Exit -= CancelStartup;
        }

        void CancelStartup(object sender, ExitEventArgs args) => shutdown.Cancel();
    }
}
