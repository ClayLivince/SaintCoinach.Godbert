using System.Text;
using Avalonia.Controls.Templates;
using Godbert.Controls;
using Godbert.Desktop;
using Godbert.Studio;

namespace Godbert.Versions;

sealed class VersionPage : PageBase
{
    const int Size = 150;
    readonly TextBox label = CreateTextBox(UiText.Versions_PatchNameOrBuild),
        scopeQuery = CreateTextBox(UiText.Versions_FilterCategories),
        query = CreateTextBox(UiText.Versions_IDNameOrPath);
    readonly ComboBox target =
            new()
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                PlaceholderText = UiText.Versions_ScanToStart,
            },
        prior =
            new()
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                PlaceholderText = UiText.Versions_NoComparison,
            },
        kind = CreateComboBox(VersionKind.All.Select(VersionKind.DisplayName)),
        mode = CreateComboBox(
            new[] { UiText.Versions_AllInTarget, UiText.Versions_TargetOnly, UiText.Versions_BaselineOnly }
        );
    readonly CheckBox exact = new() { Content = UiText.Versions_ExactID };
    readonly TextBlock notice = CreateLabel("", 13, Muted),
        count = CreateLabel("", 13, Muted),
        warning = CreateLabel("", 12, Muted);
    readonly ListBox scopes = new(),
        results = new();
    readonly TextBox timeline = CreateOutputBox();
    readonly Button prev,
        next,
        scan,
        open,
        apply;
    readonly Grid browser;
    readonly Dictionary<(string, string, string), Dictionary<string, long>> counts = new();
    CancellationTokenSource grouping = new();
    bool groupingBusy;
    readonly string stamp;
    Snapshot[] history = [];
    Coverage[] groups = [];
    int page,
        generation;
    bool changing,
        capturing;
    VersionKey? requested;
    CancellationTokenSource lookup = new();
    Snapshot? Selected => target.SelectedItem as Snapshot;
    Snapshot? Baseline => prior.SelectedItem as Snapshot;
    Snapshot? Source => mode.SelectedIndex == 2 ? Baseline : Selected;
    Snapshot? Except =>
        mode.SelectedIndex switch
        {
            1 => Baseline,
            2 => Selected,
            _ => null,
        };
    string Kind => kind.SelectedIndex < 0 ? VersionKind.Sheets : VersionKind.All[kind.SelectedIndex];
    string Scope => (scopes.SelectedItem as Coverage)?.Scope ?? "";
    VersionKey? Item => results.SelectedItem as VersionKey;

    public VersionPage(Shell shell, VersionKey? focus)
        : base(shell)
    {
        requested = focus;
        stamp = VersionStore.Stamp(ClientSession);
        var build = ClientInventory.Build(ClientSession.Packs);
        label.Text = build == "" ? Path.GetFileName(OwnerWindow.Preferences.Root) : build;
        scan = CreateButton(UiText.Versions_ScanCurrentClient, () => RunOperation(Scan), true);
        var top = GridWithColumns(
            "*,Auto,Auto",
            label,
            scan,
            CreateButton(UiText.Common_GitData, () => OwnerWindow.Navigate(PageId.GitData))
        );
        ToolTip.SetTip(scan, OwnerWindow.Preferences.VersionDirectory);
        var pickers = GridWithColumns(
            "Auto,*,Auto,*,Auto",
            CreateLabel(UiText.Versions_Target, 13, Muted),
            target,
            CreateLabel(UiText.Versions_Baseline, 13, Muted),
            prior,
            mode
        );
        prev = CreateButton(
            "‹",
            () =>
            {
                if (page > 0)
                {
                    page--;
                    Refresh(false);
                }
            }
        );
        next = CreateButton(
            "›",
            () =>
            {
                page++;
                Refresh(false);
            }
        );
        open = CreateButton(UiText.Versions_Open, () => Open(false), true);
        apply = CreateButton(UiText.Versions_FilterPage, () => Open(true));
        var toolbar = GridWithColumns(
            "Auto,*,Auto,Auto,Auto",
            kind,
            query,
            exact,
            CreateButton(UiText.Common_Search, () => Refresh()),
            CreateButton(UiText.Versions_ExportCSV, () => RunOperation(Export))
        );
        var left = CreateCard(GridWithRows("Auto,*,Auto", scopeQuery, scopes, warning), 8);
        var center = CreateCard(
            GridWithRows(
                "Auto,*,Auto",
                GridWithColumns("*,Auto,Auto", count, prev, next),
                results,
                HorizontalStack(
                    open,
                    apply,
                    CreateButton(UiText.Common_CopyID, () => OwnerWindow.Copy(Item?.Id))
                )
            ),
            8
        );
        var right = CreateCard(
            GridWithRows("Auto,*", CreateLabel(UiText.Versions_OBSERVATIONSSCANORDER, 12, Accent), timeline),
            8
        );
        InlineDiff.Compact(target);
        InlineDiff.Compact(prior);
        pickers.MaxWidth = 790;
        pickers.HorizontalAlignment = HorizontalAlignment.Right;
        shell.Comparison.Content = pickers;
        browser = GridWithRows(
            "Auto,Auto,*",
            notice,
            toolbar,
            GridWithColumns("230,*,275", left, center, right)
        );
        pickers.Bind(Control.IsEnabledProperty, browser.GetObservable(Control.IsEnabledProperty));
        View = GridWithRows("Auto,*", top, browser);
        ToolTip.SetTip(apply, UiText.Versions_OpenThisCategoryWithAllMatchesFrom);
        ToolTip.SetTip(exact, UiText.Versions_ExactIdHint);
        scopes.ItemTemplate = new FuncDataTemplate<Coverage>(
            (v, _) =>
            {
                var t = CreateLabel(v?.ToString() ?? "", 13);
                if (v != null)
                    ToolTip.SetTip(t, v + " " + v.Warning);
                return t;
            }
        );
        results.ItemTemplate = new FuncDataTemplate<VersionKey>(
            (v, _) =>
            {
                var t = CreateLabel(v?.ToString() ?? "", 13);
                if (v != null)
                    ToolTip.SetTip(t, v.ToString());
                return t;
            }
        );
        target.SelectionChanged += (_, _) =>
        {
            if (!changing)
                Rebase();
        };
        prior.SelectionChanged += (_, _) =>
        {
            if (!changing)
                Regroup();
        };
        kind.SelectionChanged += (_, _) =>
        {
            if (!changing)
            {
                query.Text = "";
                exact.IsChecked = false;
                scopeQuery.Text = "";
                Regroup();
            }
        };
        mode.SelectionChanged += (_, _) =>
        {
            if (!changing)
                Regroup();
        };
        scopes.SelectionChanged += (_, _) =>
        {
            if (!changing)
                Refresh();
        };
        scopeQuery.TextChanged += (_, _) =>
        {
            if (!changing)
                ListScopes(Scope);
        };
        results.SelectionChanged += (_, _) => Inspect();
        results.DoubleTapped += (_, _) => Open(false);
        OnEnterPressed(query, () => Refresh());
        Reload();
    }

    void Reload(string? preferred = null)
    {
        history = VersionStore.Read(OwnerWindow.Preferences.VersionDirectory, ClientSession);
        changing = true;
        target.ItemsSource = history;
        target.SelectedItem =
            history.FirstOrDefault(x => x.File == preferred)
            ?? history.FirstOrDefault(x => x.Info.Stamp == stamp)
            ?? history.FirstOrDefault();
        if (requested is { } item)
        {
            kind.SelectedIndex = Array.IndexOf(VersionKind.All, item.Kind);
            query.Text = item.Id;
            exact.IsChecked = item.Id != "";
        }
        changing = false;
        browser.IsEnabled = history.Length != 0;
        if (history.Length == 0)
        {
            notice.Text = UiText.Versions_NoSnapshotsYetScanABaselineBefore;
            OwnerWindow.SetStatus(UiText.Versions_ScansStayLocalUseWorkspaceGitData);
            return;
        }
        Rebase();
    }

    void Rebase()
    {
        changing = true;
        var other = history.Where(v => v != Selected).ToArray();
        prior.ItemsSource = other;
        prior.SelectedItem = Selected is { } targetSnapshot
            ? VersionStore.Previous(
                other,
                targetSnapshot.Info.Installation,
                targetSnapshot.Info.Client,
                targetSnapshot.Info.Captured
            )
            : null;
        mode.IsEnabled = other.Length != 0;
        mode.SelectedIndex =
            requested == null && Baseline != null && Baseline.Info.Captured < Selected?.Info.Captured ? 1 : 0;
        changing = false;
        Regroup();
        requested = null;
    }

    void Regroup()
    {
        if (Source is not { } source)
            return;
        ToolTip.SetTip(target, Selected?.ToString());
        ToolTip.SetTip(prior, Baseline?.ToString());
        var both = Except != null;
        bool uncertain =
            source.Info.Partial
            || source.Info.TablesOnly
            || Except?.Info.Partial == true
            || Except?.Info.TablesOnly == true
            || (both && !VersionStore.SameClient(source.Info, Except!.Info));
        notice.Text =
            !both ? string.Format(UiText.Versions_EntriesPresenceInOneSnapshotDoesNot, source.Info.Count)
            : uncertain ? UiText.Versions_PartialComparisonHint
            : UiText.Versions_ComparisonHint;
        if (!history.Any(s => s.Info.Stamp == stamp))
            notice.Text = UiText.Versions_CurrentBuildHasNoSnapshotYetScan + notice.Text;
        if (source.Shared)
            notice.Text += UiText.Versions_GitInventoryDatesAreObservations;
        else if (source.Info.Stamp != stamp)
            notice.Text += UiText.Versions_SwitchToTheMatchingClientToOpen;
        grouping.Cancel();
        grouping.Dispose();
        grouping = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        var ct = grouping.Token;
        groupingBusy = false;
        var focus = requested?.Scope ?? "";
        var category = Kind;
        var totals = VersionStore.Scopes(source).Where(c => c.Kind == category).ToArray();
        if (focus != "" && !totals.Any(g => g.Scope == focus))
            totals =
            [
                new Coverage(category, focus, 0, UiText.Versions_CategoryAbsentFromThisScan),
                .. totals,
            ];
        if (Except is not { } other)
        {
            groups = totals;
            ListScopes(focus);
            return;
        }
        var baseline = VersionStore.Scopes(other).Where(c => c.Kind == category).ToDictionary(c => c.Scope);
        var cacheKey = (source.File, other.File, category);
        void SetCounts(Dictionary<string, long> delta)
        {
            groups = totals
                .Select(g =>
                    g with
                    {
                        Count = delta.GetValueOrDefault(g.Scope),
                        Warning =
                            baseline.TryGetValue(g.Scope, out var priorGroup) && priorGroup.Warning != ""
                                ? string.Format(UiText.Versions_ComparisonIncomplete, priorGroup.Warning)
                                : g.Warning,
                    }
                )
                .OrderByDescending(g => g.Count)
                .ThenBy(g => g.Scope, StringComparer.Ordinal)
                .ToArray();
            groupingBusy = false;
            ListScopes(focus);
        }
        if (counts.TryGetValue(cacheKey, out var cached))
        {
            SetCounts(cached);
            return;
        }
        Work.Cancel();
        generation++;
        groupingBusy = true;
        changing = true;
        scopes.ItemsSource = null;
        results.ItemsSource = null;
        changing = false;
        prev.IsEnabled = next.IsEnabled = apply.IsEnabled = open.IsEnabled = false;
        count.Text = UiText.Versions_CountingDifferences;
        RunOperation(async () =>
        {
            try
            {
                using var comparisonProgress = OwnerWindow.TrackProgress(ct);
                var delta = await Task.Run(() => VersionStore.Counts(source, other, category, ct), ct);
                if (ct.IsCancellationRequested)
                    return;
                counts[cacheKey] = delta;
                SetCounts(delta);
            }
            catch (Exception) when (ct.IsCancellationRequested) { }
            finally
            {
                if (!ct.IsCancellationRequested)
                    groupingBusy = false;
            }
        });
    }

    void ListScopes(string scope)
    {
        if (groupingBusy)
            return;
        changing = true;
        var filtered = groups
            .Where(c => c.Scope.Contains(scopeQuery.Text ?? "", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var all = new Coverage(Kind, "", filtered.Sum(s => s.Count), "");
        scopes.ItemsSource = scopeQuery.Text is { Length: > 0 }
            ? filtered
            : new[] { all }.Concat(filtered).ToArray();
        scopes.SelectedItem = filtered.FirstOrDefault(x => x.Scope == scope);
        if (scopes.SelectedIndex < 0 && scopes.ItemCount > 0)
            scopes.SelectedIndex = 0;
        changing = false;
        Refresh();
    }

    void Refresh(bool reset = true)
    {
        if (groupingBusy || capturing || Source is not { } src)
            return;
        if (reset)
            page = 0;
        var key = Scope;
        var selected = scopes.SelectedItem as Coverage;
        var other = Except;
        var category = Kind;
        var text = query.Text?.Trim() ?? "";
        bool match = exact.IsChecked == true;
        var offset = page * Size;
        var ct = BeginOperation(UiText.Versions_ComparingSnapshots);
        var serial = ++generation;
        results.ItemsSource = null;
        prev.IsEnabled = next.IsEnabled = open.IsEnabled = apply.IsEnabled = false;
        count.Text = UiText.Versions_Reading;
        var incomplete = groups.Count(g => g.Warning != "");
        warning.Text =
            key == ""
                ? string.Format(UiText.Versions_GroupsNotices, groups.Length, incomplete)
                : selected?.Warning ?? "";
        ToolTip.SetTip(warning, warning.Text);
        if (selected == null)
        {
            count.Text = UiText.Versions_NoMatchingCategories;
            OwnerWindow.SetStatus(UiText.Versions_NoMatchingCategories);
            return;
        }
        RunOperation(async () =>
        {
            try
            {
                var rows = await Task.Run(
                    () =>
                        VersionStore
                            .Find(src, other, category, key, text, match, ct, offset, Size + 1)
                            .ToArray(),
                    ct
                );
                if (ct.IsCancellationRequested || serial != generation)
                    return;
                next.IsEnabled = rows.Length > Size;
                prev.IsEnabled = page > 0;
                results.ItemsSource = rows.Take(Size).ToArray();
                count.Text =
                    rows.Length == 0
                        ? UiText.Versions_NoMatches
                        : $"{offset + 1:N0}–{offset + Math.Min(Size, rows.Length):N0}"
                            + (next.IsEnabled ? UiText.Versions_More : "");
                if (rows.Length > 0)
                    results.SelectedIndex = 0;
                else if (match && text != "" && key != "")
                    Inspect(new VersionKey(category, key, text));
                apply.IsEnabled =
                    src.Info.Stamp == stamp && rows.Length > 0 && (key != "" || groups.Length == 1);
                OwnerWindow.SetStatus(
                    string.Format(UiText.Versions_ComparisonSummary, src.Info.Label, category)
                );
            }
            catch (Exception) when (ct.IsCancellationRequested) { }
        });
    }

    void Inspect(VersionKey? fallback = null)
    {
        lookup.Cancel();
        lookup.Dispose();
        lookup = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        var ct = lookup.Token;
        open.IsEnabled = Item != null && Source?.Info.Stamp == stamp;
        timeline.Text = "";
        if ((Item ?? fallback) is not { } item)
            return;
        var snapshots = history;
        RunOperation(async () =>
        {
            using var inspection = OwnerWindow.TrackProgress(ct);
            var text = await Task.Run(
                () => VersionStore.Timeline(snapshots, item, ct, inspection.Report),
                ct
            );
            if (ct.IsCancellationRequested)
                return;
            timeline.Text =
                $"{VersionKind.DisplayName(item.Kind)}  /  {StudioLibrary.DisplayName(item.Scope)}\n{item.Id}\n{item.Caption}\n\n"
                + text;
        });
    }

    void Open(bool filtered)
    {
        if (Item is not { } item || Source is not { } src || src.Info.Stamp != stamp)
            return;
        if (!filtered)
        {
            OwnerWindow.OpenVersion(item, null);
            return;
        }
        var other = Except;
        var text = query.Text?.Trim() ?? "";
        var match = exact.IsChecked == true;
        var ct = BeginOperation(UiText.Versions_PreparingPageFilter);
        RunOperation(async () =>
        {
            var keys = await Task.Run(
                () =>
                    VersionStore
                        .Find(src, other, item.Kind, item.Scope, text, match, ct)
                        .Select(x => x.Id)
                        .ToHashSet(),
                ct
            );
            ct.ThrowIfCancellationRequested();
            OwnerWindow.OpenVersion(
                item,
                new(item.Kind, item.Scope, keys, $"{src.Info.Label} · {item.Scope} · {keys.Count:N0}")
            );
        });
    }

    internal bool Scanning => capturing;

    internal void NewHistory()
    {
        if (!capturing && !history.Any(s => s.Info.Stamp == stamp))
            Reload();
        else if (!capturing)
            OwnerWindow.SetStatus(UiText.Versions_RefreshHistoryHint);
    }

    async Task Scan()
    {
        if (capturing)
            return;
        var name = label.Text?.Trim() ?? "";
        if (name == "")
        {
            OwnerWindow.SetStatus(UiText.Versions_EnterAVersionLabel);
            return;
        }
        var ct = BeginOperation(UiText.Versions_ScanningCurrentClient);
        lookup.Cancel();
        grouping.Cancel();
        using var scanProgress = OwnerWindow.TrackProgress(ct);
        capturing = true;
        scan.IsEnabled = browser.IsEnabled = false;
        OwnerWindow.ResetIdle();
        var settings = OwnerWindow.Preferences.ConnectionCopy();
        var progress = new Progress<string>(s =>
        {
            if (capturing && !ct.IsCancellationRequested)
                OwnerWindow.SetStatus(s);
        });
        try
        {
            var snapshot = await Task.Run(
                () =>
                    VersionStore.Capture(
                        ClientSession,
                        settings,
                        name,
                        settings.VersionDirectory,
                        ((IProgress<string>)progress).Report,
                        ct,
                        scanProgress.Report
                    ),
                ct
            );
            ct.ThrowIfCancellationRequested();
            capturing = false;
            scopeQuery.Text = query.Text = "";
            exact.IsChecked = false;
            Reload(snapshot.File);
            OwnerWindow.ResetIdle();
        }
        finally
        {
            capturing = false;
            scan.IsEnabled = true;
            browser.IsEnabled = history.Length > 0;
        }
    }

    async Task Export()
    {
        if (Source is not { } src || scopes.SelectedItem == null)
            return;
        var other = Except;
        var category = Kind;
        var section = Scope;
        var text = query.Text?.Trim() ?? "";
        bool match = exact.IsChecked == true;
        if (await OwnerWindow.ChooseSavePath($"{src.Info.Label}-{category}.csv") is not { } file)
            return;
        var ct = BeginOperation(UiText.Versions_ExportingAllMatches);
        await Task.Run(
            () =>
            {
                string tmp = file + Guid.NewGuid().ToString("N") + ".tmp";
                static string Csv(string s) =>
                    "\""
                    + (s.Length > 0 && "=+-@".Contains(s[0]) ? "'" : "")
                    + s.Replace("\"", "\"\"")
                    + "\"";
                try
                {
                    using (var writer = new StreamWriter(tmp, false, new UTF8Encoding(true)))
                    {
                        writer.WriteLine("Target,Except,Kind,Scope,ID,Caption");
                        foreach (var row in VersionStore.Find(src, other, category, section, text, match, ct))
                            writer.WriteLine(
                                string.Join(
                                    ",",
                                    new[]
                                    {
                                        src.Info.Label,
                                        other?.Info.Label ?? "",
                                        category,
                                        row.Scope,
                                        row.Id,
                                        row.Caption,
                                    }.Select(Csv)
                                )
                            );
                    }
                    ct.ThrowIfCancellationRequested();
                    File.Move(tmp, file, true);
                }
                finally
                {
                    if (File.Exists(tmp))
                        File.Delete(tmp);
                }
            },
            ct
        );
        OwnerWindow.SetStatus(string.Format(UiText.Common_FileSaved, file));
    }

    public override void Cancel()
    {
        grouping.Cancel();
        lookup.Cancel();
        groupingBusy = false;
        base.Cancel();
    }

    public override void Dispose()
    {
        base.Dispose();
        lookup.Cancel();
        lookup.Dispose();
        grouping.Cancel();
        grouping.Dispose();
    }
}
