using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Hellmachine.Link.Core.Workspaces;
using Forms = System.Windows.Forms;

namespace Hellmachine.Link.Desktop.Workspaces;

public partial class WorkspaceEditor : Window
{
    public static IReadOnlyList<AppKind> AppKinds { get; } = Enum.GetValues<AppKind>();
    private readonly ObservableCollection<ProfileDraft> drafts;
    private readonly WorkspaceManager manager;
    private readonly CancellationToken cancellationToken;
    private bool saving;
    private string activeId;

    internal WorkspaceEditor(WorkspaceManager manager, CancellationToken cancellationToken)
    {
        this.manager = manager;
        this.cancellationToken = cancellationToken;
        activeId = manager.Settings.ActiveId;
        drafts = new(manager.Settings.Workspaces.Select(p => new ProfileDraft(p, p.Id == activeId)));

        InitializeComponent();
        MonitorPicker.ItemsSource = Forms.Screen.AllScreens.Select(screen => screen.DeviceName);
        Profiles.ItemsSource = drafts;
        Profiles.SelectedItem = drafts.First(p => p.Id == activeId);
        if (!manager.CanSave)
        {
            Result.Text = "Die Profildatei ist nicht lesbar oder verwendet ein anderes Schema. Bitte zuerst die Datei sichern.";
        }
    }

    private ProfileDraft? Selected => Profiles.SelectedItem as ProfileDraft;

    private void SelectProfile(object sender, SelectionChangedEventArgs e)
    {
        if (Selected is { } profile)
        {
            profile.IsActive = profile.Id == activeId;
        }

        ProfileFields.DataContext = Selected;
        Apps.SelectedIndex = 0;
    }

    private void ChooseActive(object sender, RoutedEventArgs e)
    {
        if (Selected is { } profile)
        {
            activeId = profile.Id;
            profile.IsActive = true;
            ((CheckBox)sender).GetBindingExpression(CheckBox.IsCheckedProperty)?.UpdateTarget();
        }
    }

    private void AddProfile(object sender, RoutedEventArgs e)
    {
        if (drafts.Count >= 16) { return; }
        var draft = new ProfileDraft(WorkspaceDefaults.Profile(Guid.NewGuid().ToString("N"), "Neuer Workspace", "◇", []), false);
        drafts.Add(draft);
        Profiles.SelectedItem = draft;
    }

    private void RemoveProfile(object sender, RoutedEventArgs e)
    {
        if (drafts.Count <= 1 || Selected is not { } profile) { return; }
        drafts.Remove(profile);
        if (activeId == profile.Id) { activeId = drafts[0].Id; }
        Profiles.SelectedIndex = 0;
    }

    private void ProfileUp(object sender, RoutedEventArgs e) => Move(drafts, Profiles, -1);
    private void ProfileDown(object sender, RoutedEventArgs e) => Move(drafts, Profiles, 1);

    private void AddApp(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } profile || profile.Apps.Count >= 32) { return; }
        var draft = new AppDraft(WorkspaceDefaults.App(Guid.NewGuid().ToString("N"), "Neue App", "•"));
        profile.Apps.Add(draft);
        Apps.SelectedItem = draft;
    }

    private void RemoveApp(object sender, RoutedEventArgs e)
    {
        if (Selected is { } profile && Apps.SelectedItem is AppDraft app)
        {
            profile.Apps.Remove(app);
            Apps.SelectedIndex = 0;
        }
    }

    private void AppUp(object sender, RoutedEventArgs e)
    {
        if (Selected is { } profile) { Move(profile.Apps, Apps, -1); }
    }

    private void AppDown(object sender, RoutedEventArgs e)
    {
        if (Selected is { } profile) { Move(profile.Apps, Apps, 1); }
    }

    private static void Move<T>(ObservableCollection<T> collection, ListBox list, int step)
    {
        var from = list.SelectedIndex;
        var to = from + step;
        if (from >= 0 && to >= 0 && to < collection.Count)
        {
            collection.Move(from, to);
            list.SelectedIndex = to;
        }
    }

    private async void Apply(object sender, RoutedEventArgs e)
    {
        var next = manager.Settings with
        {
            ActiveId = activeId,
            Workspaces = drafts.Select(draft => draft.Build()).ToArray(),
        };
        await SaveAsync(next);
    }

    private async void Reset(object sender, RoutedEventArgs e)
    {
        if (manager.CanSave && MessageBox.Show(this, "Alle Workspace-Profile durch die vier Standardprofile ersetzen?",
            Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
        {
            await SaveAsync(WorkspaceDefaults.Create());
        }
    }

    private async Task SaveAsync(WorkspaceSettings next)
    {
        if (saving || cancellationToken.IsCancellationRequested) { return; }
        if (!WorkspaceValidation.IsValid(next))
        {
            Result.Text = "Namen, Compute-Profil-ID, Topbar-Höhe (36–96), Ausblendzeit (150–10000) und Layoutgrenzen prüfen.";
            return;
        }

        saving = true;
        try
        {
            if (await manager.UpdateAsync(_ => next, cancellationToken) && IsVisible)
            {
                Close();
            }
            else
            {
                Result.Text = "Die Profile konnten nicht gespeichert werden.";
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        finally { saving = false; }
    }
}
