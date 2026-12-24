using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Hellmachine.Link.Core.Monitoring;
using Hellmachine.Link.Core.Settings;

namespace Hellmachine.Link.Desktop.Monitoring;

public partial class MonitoringEditor : Window
{
    private readonly MainWindowViewModel model;
    private readonly CancellationToken cancellationToken;
    private readonly ObservableCollection<TargetDraft> drafts;
    private bool saving;

    public static IReadOnlyList<ResourceKind> ResourceKinds { get; } = Enum.GetValues<ResourceKind>();

    internal MonitoringEditor(MainWindowViewModel model, MonitoringOptions settings, CancellationToken token)
    {
        this.model = model;
        cancellationToken = token;
        drafts = new((settings.Targets ?? []).Select(target => new TargetDraft(target)));
        InitializeComponent();
        List<InterfaceOption> adapters = [new("", "Nicht zugeordnet"), .. model.Adapters];
        foreach (var id in new[] { settings.ManagementAdapterId, settings.ServerAdapterId })
        {
            if (id.Length > 0 && !adapters.Any(adapter => adapter.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
            {
                adapters.Add(new(id, $"Nicht verfügbar ({id})"));
            }
        }

        Interval.Text = settings.IntervalSeconds.ToString(CultureInfo.CurrentCulture);
        Management.ItemsSource = adapters;
        Server.ItemsSource = adapters;
        Management.SelectedValue = settings.ManagementAdapterId;
        Server.SelectedValue = settings.ServerAdapterId;
        Targets.ItemsSource = drafts;
    }

    private void AddTarget(object sender, RoutedEventArgs e)
    {
        if (drafts.Count >= 6) { return; }
        var draft = new TargetDraft(new(Guid.NewGuid().ToString("N"), "Neue Ressource", ResourceKind.Tcp, "", 443));
        drafts.Add(draft);
        Targets.SelectedItem = draft;
    }

    private void RemoveTarget(object sender, RoutedEventArgs e)
    {
        if (Targets.SelectedItem is TargetDraft draft) { drafts.Remove(draft); }
    }

    private async void Save(object sender, RoutedEventArgs e)
    {
        if (saving || cancellationToken.IsCancellationRequested) { return; }
        Targets.CommitEdit(DataGridEditingUnit.Cell, true);
        Targets.CommitEdit(DataGridEditingUnit.Row, true);
        var seconds = int.TryParse(Interval.Text, CultureInfo.CurrentCulture, out var value) ? value : 0;
        var settings = new MonitoringOptions(seconds, Management.SelectedValue as string ?? "",
            Server.SelectedValue as string ?? "", drafts.Select(draft => draft.Build()).ToArray());
        var invalid = settings.Targets!.FirstOrDefault(target => !NetworkTarget.IsValid(target));
        if (invalid is not null || !LinkSettings.IsValid(settings))
        {
            Result.Text = invalid is not null ? $"Name, Zieltyp und Adresse für „{invalid.Label}“ prüfen."
                : "Intervall prüfen und für beide Netzwerkrollen unterschiedliche Adapter wählen.";
            return;
        }

        saving = true;
        try
        {
            if (await model.SaveMonitoringAsync(settings, cancellationToken) && IsVisible) { Close(); }
            else { Result.Text = "Die Einstellungen konnten am Agenten nicht gespeichert werden."; }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        finally { saving = false; }
    }

    private sealed class TargetDraft(ResourceTarget target)
    {
        public string Label { get; set; } = target.Label;
        public ResourceKind Kind { get; set; } = target.Kind;
        public string Address { get; set; } = target.Address;
        public string Port { get; set; } = target.Port?.ToString(CultureInfo.InvariantCulture) ?? "";

        public ResourceTarget Build() => new(target.Id, Label.Trim(), Kind, Address.Trim(),
            Kind == ResourceKind.Tcp && int.TryParse(Port, CultureInfo.InvariantCulture, out var port) ? port : null);
    }
}
