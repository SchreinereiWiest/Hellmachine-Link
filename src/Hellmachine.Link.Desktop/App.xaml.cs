using System.Diagnostics;
using System.IO;
using System.Windows;
using Hellmachine.Link.Core.Diagnostics;
using Hellmachine.Link.Core.Settings;
using Hellmachine.Link.Core.Workspaces;
using Hellmachine.Link.Desktop.Shell;
using Hellmachine.Link.Windows.Ipc;
using Forms = System.Windows.Forms;

namespace Hellmachine.Link.Desktop;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        using var process = Process.GetCurrentProcess();
        if (!Environment.UserInteractive || process.SessionId == 0)
        {
            Shutdown();
            return;
        }

        var installed = e.Args.Contains("--installed", StringComparer.Ordinal);
        var autostart = e.Args.Contains("--autostart", StringComparer.Ordinal);
        if (installed && File.Exists(LinkPaths.MaintenanceFile))
        {
            if (!autostart)
            {
                MessageBox.Show("Das Setup bearbeitet gerade die Installation.", "Hellmachine Link",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }

            Shutdown();
            return;
        }

        var mutex = new Mutex(initiallyOwned: false, "Local\\Hellmachine.Link.Desktop", out var firstInstance);
        if (!firstInstance)
        {
            mutex.Dispose();
            Shutdown();
            return;
        }

        var data = LinkPaths.DesktopData(installed);
        var log = new DiagnosticLog(Path.Combine(data, "Logs", $"desktop-{process.SessionId}.jsonl"));
        var store = LinkSettings.User(Path.Combine(data, "user.json"));
        var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        Exit += (_, _) =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
            mutex.Dispose();
        };

        try
        {
            var settings = await store.LoadAsync(token);
            token.ThrowIfCancellationRequested();
            if (autostart && (!installed || !settings.CanSave || !settings.Value.StartWithWindows))
            {
                Shutdown();
                return;
            }

            var workspaceStore = LinkSettings.Workspaces(Path.Combine(data, "workspaces.json"));
            var workspaceSettings = await workspaceStore.LoadAsync(token);
            if (workspaceSettings.State == SettingsState.Defaults &&
                await workspaceStore.TrySaveAsync(workspaceSettings.Value, token))
            {
                workspaceSettings = new(workspaceSettings.Value, SettingsState.Loaded);
            }

            var workspaces = new WorkspaceManager(workspaceStore, workspaceSettings);
            var client = new LinkPipeEndpoint(installed).CreateClient(TimeSpan.FromSeconds(3));
            var viewModel = new MainWindowViewModel(installed, client, store, settings, log, workspaces);
            var window = new MainWindow(viewModel, token);
            MainWindow = window;
            var dock = new FloatingDock(window, workspaces, token);
            var topbar = new Topbar(window, dock, viewModel, token);
            window.Closed += (_, _) =>
            {
                topbar.CloseForExit();
                dock.CloseForExit();
            };
            AddTrayIcon(window, topbar, dock);

            if (!settings.CanSave)
            {
                log.Write(DiagnosticEvent.SettingsInvalid);
            }

            if (settings.State == SettingsState.Migrated)
            {
                log.Write(DiagnosticEvent.SettingsMigrated);
            }

            log.Write(DiagnosticEvent.DesktopStarted);
            topbar.Show();
            if (!autostart) { window.Show(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The desktop is shutting down.
        }
        catch (Exception)
        {
            log.Write(DiagnosticEvent.DesktopFailed);
            MessageBox.Show("Hellmachine Link konnte nicht gestartet werden.", "Hellmachine Link",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static void AddTrayIcon(MainWindow window, Topbar topbar, FloatingDock dock)
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Dashboard öffnen", null, (_, _) => window.ShowPage(DashboardPage.Overview));
        menu.Items.Add("Dock anzeigen", null, async (_, _) => await dock.RevealAsync());
        menu.Items.Add("Dock im Workspace dauerhaft ausblenden", null, async (_, _) => await dock.HidePersistentlyAsync());
        menu.Items.Add("Topbar ein-/ausblenden", null, (_, _) =>
        {
            if (topbar.IsVisible) { topbar.Hide(); }
            else { topbar.Show(); }
        });
        menu.Items.Add("Beenden", null, (_, _) => window.Close());

        var tray = new Forms.NotifyIcon
        {
            Icon = System.Drawing.SystemIcons.Application,
            Text = "Hellmachine Link",
            ContextMenuStrip = menu,
            Visible = true,
        };
        tray.DoubleClick += (_, _) => window.ShowPage(DashboardPage.Overview);
        window.Closed += (_, _) =>
        {
            tray.Dispose();
            menu.Dispose();
        };
    }
}
