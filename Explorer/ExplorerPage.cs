using System.Text;
using Godbert.Controls;
using Godbert.Desktop;
using Godbert.Reviews;
using Godbert.Versions;
using Godbert.Workspace;
using Microsoft.Data.Sqlite;

namespace Godbert.Explorer;

sealed partial class ExplorerPage : PageBase
{
    string lastContentQuery = "";
    int lastEncoding;
    readonly ComboBox packs;
    readonly TextBox filter = CreateTextBox(UiText.Explorer_SearchPathOrPasteAGamePath),
        output = CreateOutputBox();
    readonly ProgressBar typeProgress = new() { IsVisible = false, Height = 4 };
    string listingSummary = "";
    readonly TextBlock info = CreateLabel("", 13, Muted),
        count = CreateLabel("", 12, Muted);
    readonly ListBox list = new() { SelectionMode = SelectionMode.Multiple };
    readonly Outline folders;
    readonly Button group = new(),
        sort = new();
    FileGrouping grouping;
    FileOrder order;
    bool refreshingList;
    int pathRevision;
    readonly ContentControl display = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch,
    };
    readonly SemaphoreSlim gate = new(1, 1);
    Asset[] all = [],
        shown = [];
    Asset? picked;

    internal override async Task<VersionKey?> VersionItem()
    {
        if (packs.SelectedItem is not PackInfo info)
            return null;
        var file = picked;
        if (file == null)
            return new(VersionKind.Files, VersionKey.Pack(info), "");
        var ct = Lifetime.Token;
        var hashes = await Task.Run(() => ClientInventory.FullHashes(file.Pack, ct), ct);
        ct.ThrowIfCancellationRequested();
        return new(VersionKind.Files, VersionKey.Pack(info), VersionKey.AssetId(file, hashes));
    }

    public ExplorerPage(Shell w, string? initial)
        : base(w)
    {
        ExplorerFileRows.MakeCompact(list);
        list.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<Asset>(
            (asset, _) => asset == null ? null : ExplorerFileRows.Label(asset)
        );
        folders = new Outline(
            row =>
            {
                if (refreshingList)
                    return;
                if (row.File is { } asset)
                {
                    ClearReferences();
                    picked = asset;
                    RunOperation(Preview);
                }
                else if (row.Range is { } folder)
                {
                    picked = null;
                    RunOperation(Preview);
                    OwnerWindow.SetStatus(
                        string.Format(
                            UiText.Explorer_ExtractSavesTheFilesInThisFolder,
                            row.Title,
                            folder.Count
                        )
                    );
                }
            },
            compactFiles: true
        );
        grouping =
            Initial?.Kind == VersionKind.Files || !w.Preferences.FolderView ? FileGrouping.None
            : w.Preferences.GroupFilesByType ? FileGrouping.Type
            : FileGrouping.Folder;
        order = w.Preferences.ExplorerSort;
        Glyph.Set(group, "\uF07B", UiText.Explorer_Grouping);
        Glyph.Set(sort, "\uF0DC", UiText.Explorer_Sort);
        ConfigureListingMenus();
        var options = ClientSession.Archives;
        packs = CreateComboBox(
            options,
            Math.Max(
                0,
                Array.FindIndex(
                    options,
                    o =>
                        Initial is { Kind: VersionKind.Files } item
                            ? VersionKey.Pack(o) == item.Scope
                            : o.Id == 0x0a0000
                )
            )
        );
        packs.SelectionChanged += (_, _) =>
        {
            filter.Text = lastContentQuery = "";
            RunOperation(Load);
        };
        list.SelectionChanged += (_, _) =>
        {
            if (list.IsVisible && !refreshingList)
            {
                if (list.SelectedItem != null)
                    ClearReferences();
                picked = list.SelectedItem as Asset;
                RunOperation(Preview);
            }
        };
        filter.Text = initial ?? "";
        OnEnterPressed(filter, Filter);
        var tools = CreateActionMenu(
            UiText.Explorer_Tools,
            (UiText.Explorer_SearchFileContents, () => RunOperation(SearchContents)),
            (
                UiText.Explorer_SelectAll,
                () =>
                {
                    SetGrouping(FileGrouping.None, selectAll: true);
                }
            ),
            (
                UiText.Explorer_ClearSelection,
                () =>
                {
                    list.UnselectAll();
                    folders.UnselectAll();
                    picked = null;
                    RunOperation(Preview);
                }
            ),
            (
                UiText.Explorer_CollapseAll,
                () =>
                {
                    if (folders.IsVisible)
                        RebuildFolders();
                    else
                        SetGrouping(FileGrouping.Folder);
                }
            ),
            (UiText.Explorer_PathHashes, Hashes),
            (UiText.Explorer_ExportProposal, () => RunOperation(Propose)),
            (
                UiText.Explorer_ResetFilters,
                () =>
                {
                    lastContentQuery = filter.Text = "";
                    Filter();
                }
            )
        );
        Glyph.Set(tools, "\uF141", UiText.Explorer_Tools);
        var toolbar = GridWithColumns(
            "Auto,*,Auto,Auto,Auto",
            packs,
            filter,
            Glyph.Button("\uF002", UiText.Common_Search, Filter),
            Glyph.Button("\uF07C", UiText.Explorer_OpenPath, OpenPath),
            tools
        );
        display.Content = CreateLabel(UiText.Explorer_SelectAFile, 14, Muted);
        var left = CreateCard(
            GridWithRows(
                "Auto,Auto,*",
                GridWithColumns("*,Auto,Auto", count, group, sort),
                typeProgress,
                new Grid { Children = { list, folders } }
            ),
            7
        );
        var right = CreateCard(
            GridWithRows(
                "Auto,*",
                GridWithColumns(
                    "*,Auto,Auto",
                    info,
                    CreateButton(UiText.Explorer_CopyPath, () => OwnerWindow.Copy(picked?.DisplayPath)),
                    CreateButton(UiText.Explorer_Extract, () => RunOperation(Extract))
                ),
                display
            ),
            9
        );
        View = GridWithRows("Auto,*", toolbar, GridWithColumns("2*,3*", left, right));
        View.AttachedToVisualTree += (_, _) =>
        {
            if (
                !Lifetime.IsCancellationRequested
                && pathRevision != (OwnerWindow.Preferences.Paths?.Revision ?? 0)
            )
                RunOperation(() => LoadIndex(picked));
        };
        if (initial?.Contains('/') == true && Initial == null)
            RunOperation(async () =>
            {
                await Load();
                if (!Lifetime.IsCancellationRequested)
                    OpenPath();
            });
        else
            RunOperation(Load);
    }

    async Task SearchContents()
    {
        if (all.Length == 0)
        {
            OwnerWindow.SetStatus(UiText.Explorer_WaitForThePackToLoad);
            return;
        }
        var needle = CreateTextBox(UiText.Explorer_ExactTextOrHexBytesInMatching);
        needle.Text = lastContentQuery;
        var encoding = CreateComboBox(new[] { UiText.Explorer_UTF8, UiText.Explorer_Hex }, lastEncoding);
        var validation = CreateLabel("", 13, Muted);
        var dialog = new Window
        {
            Title = UiText.Explorer_SearchFileContents,
            Width = 560,
            MinWidth = 400,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        void Submit()
        {
            string term = needle.Text ?? "";
            byte[] pattern;
            try
            {
                pattern =
                    encoding.SelectedIndex == 1
                        ? Convert.FromHexString(string.Concat(term.Where(c => !char.IsWhiteSpace(c))))
                        : Encoding.UTF8.GetBytes(term);
            }
            catch (FormatException)
            {
                validation.Text = UiText.Explorer_UsePairsOfHexDigitsForExample;
                return;
            }
            if (pattern.Length == 0)
            {
                validation.Text = UiText.Explorer_EnterTextOrHexadecimalBytes;
                return;
            }
            lastContentQuery = term;
            lastEncoding = encoding.SelectedIndex;
            dialog.Close(pattern);
        }
        OnEnterPressed(needle, Submit);
        var cancel = CreateButton(UiText.Common_Cancel, () => dialog.Close());
        cancel.IsCancel = true;
        dialog.Content = CreateCard(
            VerticalStack(
                GridWithColumns("Auto,*", encoding, needle),
                GridWithColumns(
                    "*,Auto,Auto",
                    validation,
                    cancel,
                    CreateButton(UiText.Explorer_Find, Submit, true)
                )
            ),
            14
        );
        dialog.Opened += (_, _) =>
        {
            needle.Focus();
            needle.SelectAll();
        };
        var bytes = await dialog.ShowDialog<byte[]?>(OwnerWindow);
        if (bytes == null || Lifetime.IsCancellationRequested)
            return;
        filterVersion++;
        var query = filter.Text?.Trim() ?? "";
        var source = all;
        var ct = BeginOperation(UiText.Explorer_ScanningFileContents);
        activeContentScan = ct;
        var progress = new Progress<int>(n =>
        {
            if (!ct.IsCancellationRequested && activeContentScan == ct)
                OwnerWindow.SetStatus(string.Format(UiText.Explorer_ScannedMatchingFiles, n));
        });
        (Asset[] Hits, int Skipped) result;
        try
        {
            result = await Task.Run(
                () =>
                {
                    var candidates =
                        query.Length == 0
                            ? source
                            : source
                                .Where(asset =>
                                {
                                    ct.ThrowIfCancellationRequested();
                                    return asset.MatchesPath(query);
                                })
                                .ToArray();
                    return Asset.SearchContents(candidates, bytes, ct, progress);
                },
                ct
            );
            ct.ThrowIfCancellationRequested();
        }
        finally
        {
            if (activeContentScan == ct)
                activeContentScan = null;
        }
        contentResults = true;
        filterVersion++;
        shown = result.Hits;
        count.Text = listingSummary = string.Format(
            UiText.Explorer_HitsSkipped,
            shown.Length,
            result.Skipped
        );
        RebuildFolders();
        OwnerWindow.SetStatus(
            string.Format(UiText.Explorer_SkipsFilesOver48MiBAndUnreadable, listingSummary)
        );
    }

    void OpenSheet()
    {
        var name = ClientSession.Excel.SheetNameFromPath(picked?.Path);
        if (name != null)
            OwnerWindow.OpenSheet(name);
        else
            OwnerWindow.SetStatus(UiText.Explorer_SelectAnEXHOrEXDFileWith);
    }

    async Task Propose()
    {
        if (picked is not { } item)
        {
            OwnerWindow.SetStatus(UiText.Explorer_SelectAFileAndEnterItsProposed);
            return;
        }
        var input = filter.Text?.Trim() ?? "";
        if (!input.Contains('/') && !input.Contains((char)92))
            input = item.Path;
        var ct = BeginOperation(UiText.Explorer_VerifyingPathAgainstTheArchive);
        var proposal = await Task.Run(() => PathProposal.Verify(item, input), ct);
        ct.ThrowIfCancellationRequested();
        if (
            await OwnerWindow.ChooseSavePath($"path-{proposal.Pack}-{proposal.FullHash}.json")
            is not string target
        )
            return;
        await File.WriteAllTextAsync(target, proposal.ToJson(), ct);
        OwnerWindow.SetStatus(string.Format(UiText.Explorer_SavedLocalProposalNoDataSent, proposal.Evidence));
    }

    void Hashes()
    {
        string value = (filter.Text?.Contains('/') == true ? filter.Text : picked?.Path ?? filter.Text ?? "")
            .ToLowerInvariant()
            .Trim()
            .Replace('\\', '/');
        int slash = value.LastIndexOf('/');
        if (slash <= 0)
        {
            OwnerWindow.SetStatus(UiText.Explorer_EnterAFullPathInTheSearch);
            return;
        }
        BeginOperation(UiText.Explorer_PathHashes);
        ClearPreview();
        display.Content = output;
        output.Text = string.Format(
            UiText.Explorer_PathHashDetails,
            value,
            SC.Hash.Compute(value[..slash]),
            SC.Hash.Compute(value[(slash + 1)..]),
            SC.Hash.Compute(value)
        );
    }

    async Task ExportDds()
    {
        if (
            picked is not { } item
            || await Task.Run(() => TextureDecoder.Open(item.Open(), item.DisplayPath)) is not { } tex
        )
        {
            OwnerWindow.SetStatus(UiText.Explorer_SelectATexture);
            return;
        }
        if (
            await OwnerWindow.ChooseSavePath(Path.GetFileNameWithoutExtension(item.Path) + ".dds")
            is not string path
        )
            return;
        var ct = BeginOperation(UiText.Explorer_WritingTexture);
        await File.WriteAllBytesAsync(path, await Task.Run(() => ImageConverter.GetDDS(tex), ct), ct);
        OwnerWindow.SetStatus(string.Format(UiText.Common_FileSaved, path));
    }

    void OpenPath()
    {
        var path = filter.Text?.Trim().Replace('\\', '/').ToLowerInvariant() ?? "";
        if (!path.Contains('/'))
            return;
        RunOperation(async () =>
        {
            list.UnselectAll();
            folders.UnselectAll();
            var ct = BeginOperation(UiText.Explorer_LookingUpPath);
            var f = await Task.Run(() => ClientSession.Packs.GetFile(path), ct);
            ct.ThrowIfCancellationRequested();
            var i = f.Index;
            picked = new(f.Pack, (i as SC.IndexFile)?.DirectoryKey, i.FileKey, path, i.Offset, i.DatFile);
            await Preview();
        });
    }

    CancellationTokenSource indexing = new();
    string applied = "";
    int filterVersion;
    bool contentResults;
    CancellationToken? activeContentScan;
    readonly Stack<string> references = new();
    readonly Stack<string> nextReferences = new();
    internal string? CurrentPath => picked?.Path;
    internal bool CanBack => references.Count > 0;
    internal bool CanForward => nextReferences.Count > 0;

    void ClearReferences()
    {
        references.Clear();
        nextReferences.Clear();
        OwnerWindow.UpdateArrows();
    }

    internal bool TravelReference(int step)
    {
        if (!(step < 0 ? references : nextReferences).TryPop(out var path))
            return false;
        if (CurrentPath is { } prior)
            (step < 0 ? nextReferences : references).Push(prior);
        OwnerWindow.UpdateArrows();
        filter.Text = path;
        OpenPath();
        return true;
    }

    Task Load() => LoadIndex(null);

    async Task LoadIndex(Asset? previousSelection)
    {
        pathRevision = OwnerWindow.Preferences.Paths?.Revision ?? 0;
        if (packs.SelectedItem is not PackInfo pack)
            return;
        ClearReferences();
        indexing.Cancel();
        indexing.Dispose();
        indexing = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        var ct = indexing.Token;
        StopAudio();
        ClearPreview();
        sound = null;
        listing?.Cancel();
        folders.Reset([]);
        Work.Cancel();
        list.ItemsSource = null;
        picked = null;
        display.Content = null;
        all = shown = [];
        count.Text = UiText.Explorer_ReadingIndex;
        info.Text = "";
        applied = filter.Text?.Trim() ?? "";
        contentResults = false;
        filterVersion++;
        var db = OwnerWindow.Preferences.Database;
        Dictionary<(byte, long), uint>? full = null;
        bool jump = Initial is { Kind: VersionKind.Files } && Initial.Scope == VersionKey.Pack(pack);
        Asset[] Restrict(Asset[] items) =>
            !jump
                ? items
                : items
                    .Where(x =>
                        VersionFilter == null
                            ? VersionKey.AssetId(x, full!) == Initial!.Id
                            : VersionFilter.Keys.Contains(VersionKey.AssetId(x, full!))
                    )
                    .ToArray();
        var raw = await Task.Run(
            () =>
            {
                if (jump)
                    full = ClientInventory.FullHashes(
                        ClientSession.Packs.GetPack(pack.Identifier, pack.DVariant),
                        ct
                    );
                return Restrict(Asset.List(ClientSession, pack, "", ct));
            },
            ct
        );
        ct.ThrowIfCancellationRequested();
        all = raw;
        ApplyFilter(jump && raw.Length == 1 && pathsUnavailable() ? raw[0] : null);
        bool pathsUnavailable() => OwnerWindow.Preferences.Paths == null && !File.Exists(db);
        var paths = OwnerWindow.Preferences.Paths;
        if (paths == null && !File.Exists(db))
        {
            OwnerWindow.SetStatus(UiText.Explorer_SelectASignedFeedOrHashlistDb);
            return;
        }
        OwnerWindow.SetStatus(string.Format(UiText.Explorer_ResolvingNamesForFiles, all.Length));
        try
        {
            var resolved = await Task.Run(
                () =>
                {
                    if (
                        paths != null
                        && (paths.Ready || Directory.Exists(Path.Combine(paths.ReviewRoot, "approved")))
                    )
                    {
                        try
                        {
                            return Restrict(Asset.List(ClientSession, pack, db, ct, paths.ScanFeed()));
                        }
                        catch (Exception ex)
                            when (ex is not (OperationCanceledException or OutOfMemoryException))
                        {
                            Settings.Log(
                                string.Format(UiText.Explorer_PathLookupFailedUsingExplorerDB, ex.Message)
                            );
                        }
                    }
                    return Restrict(Asset.List(ClientSession, pack, db, ct));
                },
                ct
            );
            ct.ThrowIfCancellationRequested();
            all = resolved;
            if (previousSelection != null && !contentResults && picked == null)
            {
                ApplyFilter(
                    resolved.FirstOrDefault(asset =>
                        asset.Folder == previousSelection.Folder && asset.Key == previousSelection.Key
                    )
                );
                return;
            }
            if (jump && !contentResults && picked == null && applied == "")
            {
                ApplyFilter(resolved.FirstOrDefault(x => VersionKey.AssetId(x, full!) == Initial!.Id));
                return;
            }
            if (!contentResults && (picked == null || folders.IsVisible))
                ApplyFilter();
            else if (
                !contentResults
                && picked != null
                && list.SelectedItems?.Count == 1
                && ReferenceEquals(list.SelectedItem, picked)
                && applied == ""
            )
            {
                var prior = picked;
                var match = resolved.FirstOrDefault(a => a.Folder == prior.Folder && a.Key == prior.Key);
                if (match != null && sound == null)
                {
                    ApplyFilter(match);
                }
            }
            OwnerWindow.SetStatus(
                string.Format(UiText.Explorer_FilesNamed, all.Length, all.Count(a => !a.Path.StartsWith('~')))
                    + (
                        picked == null && !contentResults
                            ? UiText.Common_Ready
                            : UiText.Explorer_SearchToRefreshNames
                    )
            );
        }
        catch (Exception ex) when (ex is SqliteException or InvalidDataException or InvalidCastException)
        {
            if (!ct.IsCancellationRequested)
                OwnerWindow.SetStatus(string.Format(UiText.Explorer_ShowingIndexHashes, ErrorMessage(ex)));
        }
    }

    void Filter()
    {
        if (activeContentScan == Work.Token)
            Work.Cancel();
        applied = filter.Text?.Trim() ?? "";
        contentResults = false;
        ApplyFilter();
    }

    void ApplyFilter(Asset? select = null)
    {
        var q = applied;
        var source = all;
        int stamp = ++filterVersion;
        RunOperation(async () =>
        {
            var hits =
                q.Length == 0
                    ? source
                    : await Task.Run(() =>
                        source
                            .TakeWhile(_ =>
                                stamp == Volatile.Read(ref filterVersion) && !Lifetime.IsCancellationRequested
                            )
                            .Where(f => f.MatchesPath(q))
                            .ToArray()
                    );
            if (stamp != filterVersion || Lifetime.IsCancellationRequested)
                return;
            shown = hits;
            count.Text = listingSummary = string.Format(UiText.Explorer_Files, hits.Length, source.Length);
            RebuildFolders(select: select);
        });
    }

    async Task SaveLua(string name, SaintCoinach.Inspection.LuaListing lua, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (
            await OwnerWindow.ChooseSavePath(Path.GetFileNameWithoutExtension(name) + ".lua")
            is not string path
        )
            return;
        await File.WriteAllTextAsync(path, lua.Source, new UTF8Encoding(false), ct);
        OwnerWindow.SetStatus(string.Format(UiText.Explorer_LuaSavedSummary, lua.Disassembled, path));
    }

    async Task ConvertFile()
    {
        if (picked is not { } item)
            return;
        var f = await Task.Run(item.Open);
        if (await Task.Run(() => TextureDecoder.Open(f, item.DisplayPath)) is { } tex)
        {
            if (
                await OwnerWindow.ChooseSavePath(Path.GetFileNameWithoutExtension(item.DisplayPath) + ".png")
                is not string path
            )
                return;
            var ct = BeginOperation(UiText.Explorer_SavingPng);
            await Task.Run(() => Pictures.SavePng(TextureDecoder.Decode(tex, 0, ct), path), ct);
            OwnerWindow.SetStatus(string.Format(UiText.Common_FileSaved, path));
        }
        else if (f is SaintCoinach.Graphics.ModelFile model)
        {
            if (
                await OwnerWindow.ChooseSavePath(Path.GetFileNameWithoutExtension(item.DisplayPath) + ".obj")
                is not string path
            )
                return;
            var ct = BeginOperation(UiText.Explorer_SavingMesh);
            await Task.Run(() => Scene.FromModel(model, ct).Export(path, ct), ct);
            OwnerWindow.SetStatus(string.Format(UiText.Common_FileSaved, path));
        }
        else if (item.DisplayPath.EndsWith(".luab", StringComparison.OrdinalIgnoreCase))
        {
            var ct = BeginOperation(UiText.Explorer_ReadingLua);
            var data = await Task.Run(f.GetData, ct);
            var lua = await SaintCoinach.Inspection.LuabFile.DecompileAsync(data, ct);
            await SaveLua(item.DisplayPath, lua, ct);
        }
        else if (sound != null || item.DisplayPath.EndsWith(".scd", StringComparison.OrdinalIgnoreCase))
        {
            if (await OwnerWindow.ChooseFolder(UiText.Explorer_SaveDecodedAudio) is not string path)
                return;
            var ct = BeginOperation(UiText.Explorer_Decoding);
            int saved = await Task.Run(
                () =>
                {
                    int n = 0;
                    foreach (var (i, a) in new SaintCoinach.Sound.ScdFile(f).Entries.Index())
                    {
                        ct.ThrowIfCancellationRequested();
                        if (a == null)
                            continue;
                        var bytes = a.GetDecoded();
                        string ext = a.ExportExtension;
                        using var stream = new FileStream(
                            Path.Combine(
                                path,
                                SafeFileName(Path.GetFileName(item.DisplayPath)) + $"-{i}.{ext}"
                            ),
                            FileMode.CreateNew
                        );
                        stream.Write(bytes);
                        n++;
                    }
                    return n;
                },
                ct
            );
            OwnerWindow.SetStatus(string.Format(UiText.Explorer_SavedAudioTracks, saved));
        }
        else
            OwnerWindow.SetStatus(UiText.Explorer_SupportedConversions);
    }

    async Task Extract()
    {
        Asset[] items;
        if (folders.IsVisible && picked == null && folders.Current?.Range is { } range)
            items = range.ToArray();
        else if (folders.IsVisible)
            items = picked == null ? [] : [picked];
        else
        {
            items = list.SelectedItems?.OfType<Asset>().ToArray() ?? [];
            if (items.Length <= 1 && picked != null)
                items = [picked];
        }
        if (
            items.Length == 0
            || await OwnerWindow.ChooseFolder(UiText.Explorer_ExtractToNewFolder) is not string parent
        )
            return;
        string root = Path.Combine(parent, "Extract-" + Guid.NewGuid().ToString("N")[..10]);
        var ct = BeginOperation(string.Format(UiText.Explorer_ExtractingFiles, items.Length));
        await Task.Run(
            () =>
            {
                foreach (var f in items)
                {
                    ct.ThrowIfCancellationRequested();
                    var opened = f.Open();
                    var path = Asset.ExportName(root, f.ResolveDisplayPath(opened));
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    var bytes = Asset.Data(opened);
                    using var stream = new FileStream(path, FileMode.CreateNew);
                    stream.Write(bytes);
                }
            },
            ct
        );
        OwnerWindow.SetStatus(string.Format(UiText.Explorer_ExtractedInto, root));
    }

    public override void Cancel()
    {
        base.Cancel();
        listing?.Cancel();
        preview?.Cancel();
        model?.Cancel();
        StopAudio();
        indexing.Cancel();
        filterVersion++;
    }

    public override void Dispose()
    {
        base.Dispose();
        StopAudio();
        indexing.Cancel();
        indexing.Dispose();
        ClearPreview();
    }
}
