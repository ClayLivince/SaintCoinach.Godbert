using Godbert.Desktop;

namespace Godbert.Versions;

// The active game is always the target. Only the baseline needs a snapshot.
sealed class InlineDiff
{
    readonly ComboBox mode,
        prior;

    readonly bool partial,
        always;
    bool refreshing;
    public Snapshot? Current { get; private set; }

    public void ShowAll() => mode.SelectedIndex = 0;

    public Grid View { get; }
    public int Mode => prior.SelectedItem != null ? mode.SelectedIndex : 0;
    public Snapshot? Baseline => always || Mode > 0 ? prior.SelectedItem as Snapshot : null;
    public event Action? Changed;

    public InlineDiff(Shell w, string page, params string[] choices)
    {
        always = page is "data" or "icons" or "sounds";
        var stamp = VersionStore.Stamp(w.Data);
        partial = w.Data.Partial || w.Data.TablesOnly;
        var snapshots = VersionStore.Read(w.Preferences.VersionDirectory, w.Data);
        var all = snapshots.Where(s => s.Info.Stamp != stamp).ToArray();
        var here = Current = snapshots.FirstOrDefault(s => s.Info.Stamp == stamp);
        var client = Path.GetFileName(w.Preferences.Root);
        var installation = VersionStore.Installation(w.Data);
        var first =
            all.FirstOrDefault(s => w.CompareInstallation == installation && s.File == w.CompareFile)
            ?? VersionStore.Previous(all, installation, client, here?.Info.Captured);
        prior = new ComboBox
        {
            ItemsSource = all,
            SelectedItem = first,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = UiText.Versions_NoOtherSnapshot,
        };
        bool direct = w.Selection != null || w.FocusItem != null;
        mode = CreateComboBox(choices, direct || first == null ? 0 : w.CompareModes.GetValueOrDefault(page));
        Compact(prior);
        View = GridWithColumns("Auto,*", mode, prior);
        View.MaxWidth = 422;
        w.Comparison.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        w.Comparison.Content = View;
        View.HorizontalAlignment = HorizontalAlignment.Right;
        prior.MaxDropDownHeight = 380;
        prior.MaxWidth = 268;
        prior.MinWidth = 110;
        View.Width = 390;
        mode.IsEnabled = prior.IsEnabled = all.Length > 0;
        View.IsVisible = w.Selection == null;
        void Update()
        {
            if (refreshing)
                return;
            ToolTip.SetTip(prior, prior.SelectedItem?.ToString());
            Status("");
            w.CompareModes[page] = Mode;
            w.CompareInstallation = installation;
            w.CompareFile = (prior.SelectedItem as Snapshot)?.File;
            Changed?.Invoke();
        }
        Status("");
        prior.SelectionChanged += (_, _) => Update();
        mode.SelectionChanged += (_, _) => Update();
    }

    internal void Refresh(Shell owner)
    {
        var stamp = VersionStore.Stamp(owner.Data);
        var snapshots = VersionStore.Read(owner.Preferences.VersionDirectory, owner.Data);
        Current = snapshots.FirstOrDefault(s => s.Info.Stamp == stamp);
        var all = snapshots.Where(s => s.Info.Stamp != stamp).ToArray();
        if (prior.Items.OfType<Snapshot>().Select(s => s.File).SequenceEqual(all.Select(s => s.File)))
            return;
        string? file = (prior.SelectedItem as Snapshot)?.File;
        refreshing = true;
        try
        {
            prior.ItemsSource = all;
            prior.SelectedItem =
                all.FirstOrDefault(s => s.File == file)
                ?? VersionStore.Previous(
                    all,
                    VersionStore.Installation(owner.Data),
                    Path.GetFileName(owner.Preferences.Root),
                    Current?.Info.Captured
                );
            mode.IsEnabled = prior.IsEnabled = all.Length > 0;
            if (all.Length == 0)
                mode.SelectedIndex = 0;
        }
        finally
        {
            refreshing = false;
        }
        Status("");
        if ((prior.SelectedItem as Snapshot)?.File != file)
            Changed?.Invoke();
    }

    internal static void Compact(ComboBox combo)
    {
        combo.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<Snapshot>(
            (s, _) =>
            {
                if (s == null)
                    return null;
                var info = s.Info;
                var label = info.Label;
                if (label.Length > 10 && label[4] == '.' && label[7] == '.' && label.EndsWith(".0000.0000"))
                    label = label[..10];
                // The active client is excluded from the baseline list, so comparing only
                // the remaining labels misses the common two-client, same-build case.
                var client = info.Client;
                var text = string.Equals(client, label, StringComparison.OrdinalIgnoreCase)
                    ? label
                    : $"{client} · {label}";
                if (
                    combo
                        .Items.OfType<Snapshot>()
                        .Count(other => other.Info.Label == info.Label && other.Info.Client == client) > 1
                )
                    text += $" · {info.Captured.ToLocalTime():MM-dd HH:mm}";
                var line = CreateLabel(text, 13);
                line.TextTrimming = TextTrimming.CharacterEllipsis;
                ToolTip.SetTip(line, s.ToString());
                return line;
            }
        );
    }

    public void Status(string message, bool incomplete = false)
    {
        var s = Baseline;
        bool warn = s != null && (incomplete || partial || s.Info.Partial || s.Info.TablesOnly);
        ToolTip.SetTip(
            prior,
            !mode.IsEnabled
                ? UiText.Versions_BaselineHint
                : prior.SelectedItem + (warn ? UiText.Versions_IncompleteDataHint : "")
        );
    }
}
