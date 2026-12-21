using Godbert.Controls;
using Godbert.Desktop;
using Godbert.Versions;

namespace Godbert.Maps;

sealed class MapsPage : PageBase
{
    readonly ListBox list = new();
    readonly TextBox filter = CreateTextBox(UiText.Maps_IDRegionOrPlace);
    readonly CheckBox mask = new() { Content = UiText.Maps_ApplyMask, IsChecked = true };
    readonly PicturePane pane = new();
    readonly TextBlock name = CreateLabel("", 15, Accent);
    readonly SemaphoreSlim gate = new(1, 1);
    readonly ComboBox expansion = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    (Named<Xiv.Map> Entry, int Version)[] maps = [];
    bool filtering;

    static int ExpansionId(Xiv.Map map)
    {
        try
        {
            // Zero is the base game, even if a zero link resolves to null.
            if (map.TerritoryType is { RowId: > 0 } territory)
                return territory.ExVersionId;
        }
        catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { }
        return -1;
    }

    void FilterMaps(int? preferred = null)
    {
        if (filtering || expansion.SelectedItem is not Named<int?> choice)
            return;
        int? keep = preferred ?? CurrentKey;
        var query = filter.Text?.Trim() ?? "";
        var visible = maps.Where(m =>
                (choice.Value == null || m.Version == choice.Value)
                && m.Entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            )
            .Select(m => m.Entry)
            .ToArray();
        filtering = true;
        try
        {
            list.ItemsSource = visible;
            list.SelectedItem =
                visible.FirstOrDefault(m => m.Value.RowId == keep) ?? visible.FirstOrDefault();
            if (list.SelectedItem is { } selected)
                list.ScrollIntoView(selected);
        }
        finally
        {
            filtering = false;
        }
        if (CurrentKey != keep || preferred != null || pixels == null)
            RunOperation(Preview);
    }

    Pixels? pixels;
    internal int? CurrentKey => Current?.RowId;
    Xiv.Map? Current => (list.SelectedItem as Named<Xiv.Map>)?.Value;

    internal override Task<VersionKey?> VersionItem() =>
        Task.FromResult<VersionKey?>(
            Current is { } m ? new(VersionKind.Maps, "Map", m.RowId.ToString()) : null
        );

    public MapsPage(Shell w, int? id)
        : base(w)
    {
        ToolTip.SetTip(expansion, UiText.Maps_FilterByExVersion);
        expansion.SelectionChanged += (_, _) => FilterMaps();
        filter.TextChanged += (_, _) => FilterMaps();
        list.SelectionChanged += (_, _) =>
        {
            if (!filtering)
                RunOperation(Preview);
        };
        mask.IsCheckedChanged += (_, _) => RunOperation(Preview);
        var controls = HorizontalStack(
            mask,
            CreateButton(
                UiText.Common_Table,
                () =>
                {
                    if (Current is { } m)
                        OwnerWindow.OpenSheet("Map", m.RowId);
                }
            ),
            CreateButton(
                UiText.Maps_Terrain,
                () =>
                {
                    if (Current?.TerritoryType is { } t)
                        OwnerWindow.Navigate(PageId.Studio, "territory:" + t.RowId);
                }
            ),
            CreateButton(
                UiText.Common_SavePNG,
                () =>
                    RunOperation(async () =>
                    {
                        if (
                            pixels is { } image
                            && Current is { } m
                            && await OwnerWindow.ChooseSavePath($"Map-{m.RowId}.png") is string file
                        )
                        {
                            await Task.Run(() => Pictures.SavePng(image, file));
                            OwnerWindow.SetStatus(string.Format(UiText.Common_FileSaved, file));
                        }
                    }),
                true
            )
        );
        View = GridWithColumns(
            "300,*",
            CreateCard(GridWithRows("Auto,Auto,*", expansion, filter, list), 8),
            GridWithRows("Auto,Auto,*", controls, name, CreateCard(pane.View))
        );
        RunOperation(async () =>
        {
            var ct = BeginOperation(UiText.Maps_IndexingMaps);
            var items = await Task.Run(
                () =>
                    ClientSession
                        .Tables.Map.Where(m => !string.IsNullOrEmpty(m.Id.ToString()))
                        .Select(m =>
                            (
                                Entry: new Named<Xiv.Map>(
                                    $"{m.RowId}   {m.PlaceName}  {m.PlaceNameSub}  {m.PlaceNameRegion}  {m.Id}",
                                    m
                                ),
                                Version: ExpansionId(m)
                            )
                        )
                        .ToArray(),
                ct
            );
            ct.ThrowIfCancellationRequested();
            maps = items
                .Where(x => Included(VersionKind.Maps, "Map", x.Entry.Value.RowId.ToString()))
                .ToArray();
            filtering = true;
            expansion.ItemsSource = maps.Select(m => m.Version)
                .Distinct()
                .OrderBy(v => v < 0)
                .ThenBy(v => v)
                .Select(v => new Named<int?>(ExpansionName(v), v))
                .Prepend(new(UiText.Common_AllExVersions, null))
                .ToArray();
            expansion.SelectedIndex = 0;
            filtering = false;
            FilterMaps(id);
        });
    }

    async Task Preview()
    {
        var ct = BeginOperation(UiText.Maps_LoadingMap);
        pixels = null;
        pane.Dispose();
        name.Text = "";
        if (Current is not { } m)
            return;
        bool apply = mask.IsChecked == true;
        await gate.WaitAsync(ct);
        try
        {
            var p = await Task.Run(
                () =>
                {
                    var tex =
                        m.MediumImage
                        ?? m.SmallImage
                        ?? throw new IOException(UiText.Maps_MapTextureUnavailable);
                    if ((long)tex.Image.Width * tex.Image.Height > 16777216)
                        throw new InvalidDataException(UiText.Maps_MapExceedsPreviewBudget);
                    var data = tex.Decode(apply);
                    return new Pixels(
                        data.Width,
                        data.Height,
                        data.Bgra,
                        $"{m.Id}  ·  {data.Width} × {data.Height}"
                    );
                },
                ct
            );
            ct.ThrowIfCancellationRequested();
            pane.Show(p);
            pixels = p;
            name.Text = list.SelectedItem?.ToString();
            OwnerWindow.SetStatus(p.Info);
        }
        finally
        {
            gate.Release();
        }
    }

    public override void Dispose()
    {
        base.Dispose();
        pane.Dispose();
        pixels = null;
    }
}
