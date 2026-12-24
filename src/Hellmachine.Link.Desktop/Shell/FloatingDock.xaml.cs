using System.Diagnostics;
using System.Drawing;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Hellmachine.Link.Core.Workspaces;
using Hellmachine.Link.Windows.Shell;
using Forms = System.Windows.Forms;

namespace Hellmachine.Link.Desktop.Shell;

public partial class FloatingDock : Window
{
    private readonly MainWindow dashboard;
    private readonly WorkspaceManager manager;
    private readonly CancellationToken cancellationToken;
    private readonly DispatcherTimer timer;
    private DockTile[] tiles = [];
    private readonly Stopwatch idle = Stopwatch.StartNew();
    private readonly Stopwatch sinceInspection = Stopwatch.StartNew();
    private Rectangle positioned;
    private nint handle;
    private bool inspecting;
    private bool launching;
    private bool layoutMenuOpen;
    private bool shuttingDown;

    internal FloatingDock(MainWindow dashboard, WorkspaceManager manager, CancellationToken cancellationToken)
    {
        this.dashboard = dashboard;
        this.manager = manager;
        this.cancellationToken = cancellationToken;
        InitializeComponent();
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(175) };
        timer.Tick += Tick;
        manager.Changed += ProfilesChanged;
        ProfilesChanged(null, EventArgs.Empty);
        Closing += (_, args) =>
        {
            if (!shuttingDown) { args.Cancel = true; Hide(); }
        };
        Closed += (_, _) =>
        {
            timer.Stop();
            manager.Changed -= ProfilesChanged;
        };
    }

    internal void CloseForExit()
    {
        shuttingDown = true;
        Close();
    }

    internal async Task RevealAsync()
    {
        try
        {
            if (tiles.Length == 0)
            {
                dashboard.ShowPage(DashboardPage.Workspaces);
                return;
            }

            if (manager.Active.Dock is { Enabled: false } or { Hidden: true })
            {
                if (!await SetHiddenAsync(false)) { return; }
            }

            idle.Restart();
            ShowWithoutFocus(TargetMonitor.Resolve(manager.Active.MonitorId));
            Activate();
            Tiles.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    internal async Task HidePersistentlyAsync()
    {
        try { await SetHiddenAsync(true); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private Task<bool> SetHiddenAsync(bool hidden) =>
        manager.UpdateAsync(settings => settings with
        {
            Workspaces = settings.Workspaces.Select(profile => profile.Id == settings.ActiveId
                ? profile with { Dock = profile.Dock with { Hidden = hidden, Enabled = hidden ? profile.Dock.Enabled : true } }
                : profile).ToArray(),
        }, cancellationToken);

    private void ProfilesChanged(object? sender, EventArgs e)
    {
        var profile = manager.Active;
        tiles = profile.Apps.OrderByDescending(app => app.Pinned).Select(app => new DockTile(app)).ToArray();
        Tiles.ItemsSource = tiles;
        ShowMessage("");
        idle.Restart();
        if (tiles.Length > 0 && profile.Dock is { Enabled: true, Hidden: false })
        {
            timer.Start();
            if (IsVisible) { Position(TargetMonitor.Resolve(profile.MonitorId)); }
        }
        else
        {
            timer.Stop();
            if (IsVisible) { Hide(); }
        }
    }

    private async void Tick(object? sender, EventArgs e)
    {
        var profile = manager.Active;
        var monitor = TargetMonitor.Resolve(profile.MonitorId);
        var pointer = Forms.Cursor.Position;
        var area = monitor.WorkingArea;
        var middle = Math.Abs(pointer.X - (area.Left + area.Width / 2));
        var edge = monitor.Bounds.Contains(pointer) && middle <= Math.Max(40, area.Width / 4) &&
            (pointer.Y >= monitor.Bounds.Bottom - 4 || Math.Abs(pointer.Y - area.Bottom) <= 4);
        var engaged = IsVisible && (positioned.Contains(pointer) || IsKeyboardFocusWithin || edge || layoutMenuOpen);
        if (engaged) { idle.Restart(); }

        switch (DockVisibility.Evaluate(profile.Dock, IsVisible, edge, engaged, idle.Elapsed))
        {
            case DockTransition.Show:
                idle.Restart();
                ShowWithoutFocus(monitor);
                break;
            case DockTransition.Hide:
                Hide();
                break;
        }

        if (!IsVisible) { return; }
        Position(monitor);
        if (!inspecting && sinceInspection.ElapsedMilliseconds >= 1800)
        {
            var inspected = tiles;
            inspecting = true;
            sinceInspection.Restart();
            try
            {
                var appDefinitions = inspected.Select(tile => tile.App).ToArray();
                var activity = await Task.Run(() => AppLauncher.Inspect(appDefinitions), cancellationToken);
                if (ReferenceEquals(inspected, tiles) && !cancellationToken.IsCancellationRequested)
                {
                    foreach (var tile in inspected)
                    {
                        tile.SetActivity(activity.GetValueOrDefault(tile.App.Id));
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            finally { inspecting = false; }
        }
    }

    private void ShowWithoutFocus(Forms.Screen monitor)
    {
        handle = new WindowInteropHelper(this).EnsureHandle();
        Position(monitor);
        if (!IsVisible)
        {
            Show();
            positioned = Rectangle.Empty;
        }
        Position(monitor);
    }

    private void Position(Forms.Screen monitor)
    {
        if (handle == 0) { return; }
        var area = monitor.WorkingArea;
        var margin = PanelInterop.Scale(8, handle);
        var width = Math.Min(PanelInterop.Scale(Math.Clamp(tiles.Length * 82 + 14, 160, 1400), handle),
            Math.Max(1, area.Width - 2 * margin));
        var height = PanelInterop.Scale(Message.Visibility == Visibility.Visible ? 90 : 68, handle);
        var bounds = new Rectangle(area.Left + (area.Width - width) / 2, area.Bottom - height - margin, width, height);
        if (positioned == bounds) { return; }
        PanelInterop.Move(handle, bounds);
        positioned = bounds;
    }

    private async void ActivateTile(object sender, RoutedEventArgs e) =>
        await OpenTileAsync(sender, arrange: false);

    private async void ArrangeTile(object sender, RoutedEventArgs e) =>
        await OpenTileAsync(sender, arrange: true);

    private void LayoutMenuOpened(object sender, RoutedEventArgs e) => layoutMenuOpen = true;
    private void LayoutMenuClosed(object sender, RoutedEventArgs e) => layoutMenuOpen = false;

    private async Task OpenTileAsync(object sender, bool arrange)
    {
        if (launching || sender is not FrameworkElement { DataContext: DockTile tile } || !tiles.Contains(tile)) { return; }
        switch (tile.App.Kind)
        {
            case AppKind.Dashboard: dashboard.ShowPage(DashboardPage.Overview); return;
            case AppKind.Settings: dashboard.ShowPage(DashboardPage.Settings); return;
            case AppKind.Compute: dashboard.ShowPage(DashboardPage.Compute); return;
        }

        launching = true;
        try
        {
            var monitorId = manager.Active.MonitorId;
            var openedTiles = tiles;
            (LaunchResult result, PlacementResult? layout) = arrange && tile.App.Placement is { } rule
                ? await Task.Run(() => AppLauncher.OpenAndArrangeAsync(tile.App, rule, WorkArea, cancellationToken), cancellationToken)
                : (await Task.Run(() => AppLauncher.Open(tile.App), cancellationToken), null);
            if (!tiles.Contains(tile)) { return; }
            ShowMessage(result switch
            {
                LaunchResult.Started or LaunchResult.Focused => layout switch
                {
                    PlacementResult.NoWindow => "Kein passendes Fenster im Vordergrund gefunden.",
                    PlacementResult.Maximized => "Das Fenster ist maximiert. Zum Anordnen zuerst wiederherstellen.",
                    PlacementResult.TooSmall => "Der Layoutbereich ist kleiner als die Mindestgröße des Fensters.",
                    PlacementResult.Unavailable => "Das Fenster konnte sicher nicht angeordnet werden.",
                    _ => "",
                },
                LaunchResult.FocusDenied => "Windows hat den Fokuswechsel abgelehnt.",
                LaunchResult.NoMainWindow => "Die App läuft bereits. Es ist kein geeignetes Fenster zum Fokussieren sichtbar.",
                LaunchResult.ConfigureTarget => WorkspaceValidation.TargetError(tile.App) ?? "App-Ziel im Profil konfigurieren.",
                LaunchResult.MissingTarget => "Die App oder das Verknüpfungsziel wurde nicht gefunden.",
                LaunchResult.RequiresNormalSession => "Die App benötigt eine normale Link-Sitzung und ein Ziel ohne erhöhte Rechte.",
                _ => "Die App konnte nicht geöffnet werden.",
            });
            sinceInspection.Restart();

            WindowBounds? WorkArea(string requested)
            {
                if (!ReferenceEquals(openedTiles, Volatile.Read(ref tiles))) { return null; }
                var screens = Forms.Screen.AllScreens;
                var screen = screens.FirstOrDefault(item => item.DeviceName.Equals(requested, StringComparison.OrdinalIgnoreCase))
                    ?? screens.FirstOrDefault(item => item.DeviceName.Equals(monitorId, StringComparison.OrdinalIgnoreCase))
                    ?? Forms.Screen.PrimaryScreen;
                var area = screen?.WorkingArea;
                return area is { Width: > 0, Height: > 0 } bounds
                    ? new(bounds.X, bounds.Y, bounds.Width, bounds.Height) : null;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        finally { launching = false; }
    }

    private void ShowMessage(string text)
    {
        Message.Text = text;
        Message.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        idle.Restart();
    }
}
