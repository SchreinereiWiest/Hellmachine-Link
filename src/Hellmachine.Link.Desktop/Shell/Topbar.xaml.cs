using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Hellmachine.Link.Core.Workspaces;
using Hellmachine.Link.Windows.Shell;

namespace Hellmachine.Link.Desktop.Shell;

public partial class Topbar : Window
{
    private readonly MainWindow dashboard;
    private readonly FloatingDock dock;
    private readonly WorkspaceManager manager;
    private readonly CancellationToken cancellationToken;
    private readonly DispatcherTimer clock;
    private AppbarReservation? reservation;
    private HwndSource? source;
    private string? positionedMonitor;
    private System.Drawing.Rectangle? placedBounds;
    private bool syncing;
    private bool positionQueued;
    private bool shuttingDown;

    internal Topbar(MainWindow dashboard, FloatingDock dock, MainWindowViewModel model, CancellationToken cancellationToken)
    {
        this.dashboard = dashboard;
        this.dock = dock;
        manager = model.Workspaces;
        this.cancellationToken = cancellationToken;
        InitializeComponent();
        DataContext = model;

        clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        clock.Tick += (_, _) => ReadClock();
        manager.Changed += ProfilesChanged;
        SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(this) is HwndSource windowSource)
            {
                source = windowSource;
                source.AddHook(WindowMessage);
                reservation = new AppbarReservation(source.Handle);
            }
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { ReadClock(); clock.Start(); QueuePosition(); }
            else { clock.Stop(); reservation?.Release(); placedBounds = null; }
        };
        SizeChanged += (_, _) =>
        {
            Telemetry.Visibility = ActualWidth >= 1220 ? Visibility.Visible : Visibility.Collapsed;
            Indicators.Visibility = ActualWidth >= 870 ? Visibility.Visible : Visibility.Collapsed;
        };
        Closing += (_, args) =>
        {
            reservation?.Release();
            if (!shuttingDown) { args.Cancel = true; Hide(); }
        };
        Closed += (_, _) =>
        {
            clock.Stop();
            source?.RemoveHook(WindowMessage);
            manager.Changed -= ProfilesChanged;
        };
        ProfilesChanged(null, EventArgs.Empty);
    }

    internal void CloseForExit()
    {
        shuttingDown = true;
        Close();
    }

    private void ReadClock() => ClockText.Text = DateTime.Now.ToString("HH:mm", CultureInfo.CurrentCulture);

    private void ProfilesChanged(object? sender, EventArgs e)
    {
        syncing = true;
        Profiles.ItemsSource = manager.Settings.Workspaces;
        Profiles.SelectedItem = manager.Active;
        syncing = false;
        QueuePosition();
    }

    private async void SelectProfile(object sender, SelectionChangedEventArgs e)
    {
        if (syncing || Profiles.SelectedItem is not Workspace profile || profile.Id == manager.Active.Id) { return; }
        try
        {
            if (!await manager.SelectAsync(profile.Id, cancellationToken)) { ProfilesChanged(null, EventArgs.Empty); }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private void OpenDashboard(object sender, RoutedEventArgs e) => dashboard.ShowPage(DashboardPage.Overview);
    private void OpenSettings(object sender, RoutedEventArgs e) => dashboard.ShowPage(DashboardPage.Settings);
    private async void OpenDock(object sender, RoutedEventArgs e) => await dock.RevealAsync();

    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == PanelInterop.ExplorerRestarted)
        {
            reservation?.ExplorerRestarted();
        }

        if (message is PanelInterop.DpiChanged or PanelInterop.DisplayChanged or PanelInterop.SettingsChanged ||
            message == PanelInterop.ExplorerRestarted ||
            (message == PanelInterop.AppbarNotification && wParam == 1))
        {
            QueuePosition();
        }

        return 0;
    }

    private void QueuePosition()
    {
        if (positionQueued || !IsVisible || source is null) { return; }
        positionQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            positionQueued = false;
            if (!IsVisible || source is null) { return; }
            var profile = manager.Active;
            var monitor = TargetMonitor.Resolve(profile.MonitorId);
            var work = monitor.WorkingArea;
            if (positionedMonitor != monitor.DeviceName)
            {
                reservation?.Release();
                PanelInterop.Move(source.Handle, new(work.Left, work.Top, work.Width, profile.Topbar.Height));
                positionedMonitor = monitor.DeviceName;
                placedBounds = null;
            }

            var height = PanelInterop.Scale(profile.Topbar.Height, source.Handle);
            System.Drawing.Rectangle? reserved = null;
            if (profile.Topbar.ReserveEdge) { reserved = reservation?.Position(monitor.Bounds, height); }
            else { reservation?.Release(); }
            var bounds = reserved ?? new(work.Left, work.Top, work.Width, height);
            if (bounds != placedBounds)
            {
                PanelInterop.Move(source.Handle, bounds);
                placedBounds = bounds;
                reservation?.WindowMoved();
            }
        }, DispatcherPriority.Background);
    }
}
