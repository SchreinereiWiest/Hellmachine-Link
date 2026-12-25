using System.Collections.ObjectModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Hellmachine.Link.Core.Computing;

namespace Hellmachine.Link.Desktop.Computing;

public partial class ComputeEditor : Window
{
    private readonly MainWindowViewModel model;
    private readonly ComputeConfiguration initial;
    private readonly CancellationToken cancellationToken;
    private readonly ObservableCollection<RuleDraft> drafts;
    private bool saving;

    internal ComputeEditor(MainWindowViewModel model, ComputeConfiguration initial, CancellationToken token)
    {
        this.model = model;
        this.initial = initial;
        cancellationToken = token;
        drafts = new(initial.Rules.Select(rule => new RuleDraft(rule)));

        InitializeComponent();
        Mode.ItemsSource = new DisplayOption<HarnessMode>[]
        {
            new(HarnessMode.Disabled, "Aus"), new(HarnessMode.Mock, "Lokaler Mock"),
            new(HarnessMode.Pending, "Produktivvertrag ausstehend"), new(HarnessMode.DraftTest, "HTTPS-Entwurfstest"),
        };
        Mode.SelectedValue = initial.Harness.Mode;
        BaseUrl.Text = initial.Harness.BaseUrl;
        Interval.Text = Format(initial.Harness.HeartbeatSeconds);
        Idle.Text = Format(initial.IdleThresholdSeconds);
        Unattended.IsChecked = initial.AllowUnattended;
        Rules.ItemsSource = drafts;
        Closing += (_, args) => args.Cancel |= saving;
    }

    private void AddRule(object sender, RoutedEventArgs e)
    {
        if (drafts.Count >= 16) { return; }
        var rule = new RuleDraft(new("workspace-" + Guid.NewGuid().ToString("N")[..8], [JobKind.Chat], 25, 30, 2048, 1, []));
        drafts.Add(rule);
        Rules.SelectedItem = rule;
    }

    private void RemoveRule(object sender, RoutedEventArgs e)
    {
        if (drafts.Count > 1 && Rules.SelectedItem is RuleDraft rule) { drafts.Remove(rule); }
    }

    private async void Save(object sender, RoutedEventArgs e)
    {
        if (saving || cancellationToken.IsCancellationRequested) { return; }
        Rules.CommitEdit(DataGridEditingUnit.Cell, true);
        Rules.CommitEdit(DataGridEditingUnit.Row, true);
        var mode = Mode.SelectedValue is HarnessMode selected ? selected : HarnessMode.Disabled;
        var next = initial with
        {
            Harness = new(mode, BaseUrl.Text.Trim(), Parse(Interval.Text)),
            AllowUnattended = Unattended.IsChecked == true,
            IdleThresholdSeconds = Parse(Idle.Text),
            Rules = drafts.Select(rule => rule.Build()).ToArray(),
        };
        if (!ComputeValidation.IsValid(next))
        {
            Result.Text = "HTTPS-URL, Zeitgrenzen, eindeutige Profil-IDs und Ressourcenreserven prüfen.";
            return;
        }

        if (mode == HarnessMode.DraftTest && next.Harness != initial.Harness &&
            MessageBox.Show(this, "Die angegebene HTTPS-Adresse für den Entwurfs-Vertrag kontaktieren?", Title,
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }

        var secret = Encoding.UTF8.GetBytes(Token.Password);
        Token.Clear();
        saving = true;
        var complete = false;
        try
        {
            if (secret.Length > 0 && (mode is not (HarnessMode.Pending or HarnessMode.DraftTest) ||
                next.Harness.BaseUrl.Length == 0 || !ComputeValidation.IsBearer(secret)))
            {
                Result.Text = "Für den Token eine gültige HTTPS-Adresse und Pending oder HTTPS-Entwurfstest wählen.";
                return;
            }

            if (!await model.UpdateComputeAsync(next, cancellationToken))
            {
                Result.Text = "Die Agent-Einstellungen konnten nicht gespeichert werden.";
                return;
            }

            if (secret.Length > 0 && !await model.StoreHarnessCredentialAsync(secret, cancellationToken))
            {
                Result.Text = "Einstellungen gespeichert. Token konnte im Dienstkonto nicht geschützt gespeichert werden.";
                return;
            }

            complete = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
            saving = false;
        }

        if (complete) { Close(); }
    }

    private static string Format(int value) => value.ToString(CultureInfo.CurrentCulture);
    private static int Parse(string value) => int.TryParse(value, CultureInfo.CurrentCulture, out var number) ? number : -1;

    private sealed class RuleDraft(WorkspaceRule rule)
    {
        public string Id { get; set; } = rule.Id;
        public bool Chat { get; set; } = rule.Classes.Contains(JobKind.Chat);
        public bool Embedding { get; set; } = rule.Classes.Contains(JobKind.Embedding);
        public bool Image { get; set; } = rule.Classes.Contains(JobKind.Image);
        public bool Transcode { get; set; } = rule.Classes.Contains(JobKind.Transcode);
        public string Cpu { get; set; } = Format(rule.CpuReserve);
        public string Gpu { get; set; } = Format(rule.GpuReserve);
        public string Vram { get; set; } = Format(rule.VramReserveMiB);
        public string Parallel { get; set; } = Format(rule.ParallelLimit);
        public string Processes { get; set; } = string.Join(", ", rule.PriorityProcesses);

        public WorkspaceRule Build()
        {
            List<JobKind> kinds = [];
            if (Chat) { kinds.Add(JobKind.Chat); }
            if (Embedding) { kinds.Add(JobKind.Embedding); }
            if (Image) { kinds.Add(JobKind.Image); }
            if (Transcode) { kinds.Add(JobKind.Transcode); }
            return new(Id.Trim(), kinds, Parse(Cpu), Parse(Gpu), Parse(Vram), Parse(Parallel),
                Processes.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        }
    }
}
