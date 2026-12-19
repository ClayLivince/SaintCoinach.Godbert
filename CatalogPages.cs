using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;

namespace Godbert;

sealed record Named<T>(string Name, T Value)
{
    public override string ToString() => Name;
}

sealed class MapsPage : Page
{
    readonly ListBox list = new();
    readonly TextBox filter = Input("ID, region or place");
    readonly CheckBox mask = new() { Content = "Apply mask", IsChecked = true };
    readonly PicturePane pane = new();
    readonly TextBlock name = Label("", 15, Accent);
    readonly SemaphoreSlim gate = new(1, 1);
    Named<Xiv.Map>[] maps = [];
    Pixels? pixels;
    internal int? CurrentKey=>Current?.RowId;
    Xiv.Map? Current => (list.SelectedItem as Named<Xiv.Map>)?.Value;

    internal override Task<VersionKey?> VersionItem()=>Task.FromResult<VersionKey?>(Current is {} m ? new("Maps","Map",m.RowId.ToString()) : null);
    public MapsPage(Shell w, int? id) : base(w)
    {
        filter.TextChanged += (_, _) => list.ItemsSource = maps.Where(m => m.Name.Contains(filter.Text ?? "", StringComparison.OrdinalIgnoreCase)).ToArray();
        list.SelectionChanged += (_, _) => Run(Preview);
        mask.IsCheckedChanged += (_, _) => Run(Preview);
        var controls = Row(mask, Btn("Table", () => { if (Current is { } m) W.Jump("Map", m.RowId); }),
            Btn("Terrain", () => { if (Current?.TerritoryType is { } t) W.Navigate(3, "territory:" + t.RowId); }),
            Btn("Save PNG", () => Run(async () =>
            {
                if (pixels is { } image && Current is { } m && await W.Save($"Map-{m.RowId}.png") is string file)
                { await Task.Run(() => Pictures.SavePng(image, file)); W.Status("Saved " + file); }
            }), true));
        View = H("300,*", Card(V("Auto,*", filter, list), 8), V("Auto,Auto,*", controls, name, Card(pane.View)));
        Run(async () =>
        {
            var ct = Begin("Indexing maps…");
            var items = await Task.Run(() => S.Tables.Map.Where(m => !string.IsNullOrEmpty(m.Id.ToString())).Select(m =>
                new Named<Xiv.Map>($"{m.RowId}   {m.PlaceName}  {m.PlaceNameSub}  {m.PlaceNameRegion}  {m.Id}", m)).ToArray(), ct);
            ct.ThrowIfCancellationRequested(); maps = items.Where(x=>Included("Maps","Map",x.Value.RowId.ToString())).ToArray(); list.ItemsSource = maps;
            list.SelectedItem = maps.FirstOrDefault(m => m.Value.RowId == id) ?? maps.FirstOrDefault();
        });
    }
    async Task Preview()
    {
        var ct = Begin("Loading map…"); pixels = null; pane.Dispose();
        if (Current is not { } m) return;
        bool apply = mask.IsChecked == true;
        await gate.WaitAsync(ct);
        try
        {
            var p = await Task.Run(() =>
            {
                var tex = m.MediumImage ?? m.SmallImage ?? throw new IOException("Map texture unavailable.");
                if ((long)tex.Image.Width * tex.Image.Height > 16777216) throw new InvalidDataException("Map exceeds preview budget.");
                var data = tex.Decode(apply);
                return new Pixels(data.Width, data.Height, data.Bgra, $"{m.Id}  ·  {data.Width} × {data.Height}");
            }, ct);
            ct.ThrowIfCancellationRequested(); pane.Show(p); pixels = p; name.Text = list.SelectedItem?.ToString(); W.Status(p.Info);
        }
        finally { gate.Release(); }
    }
    public override void Dispose() { base.Dispose(); pane.Dispose(); pixels = null; }
}

sealed class DefinitionsPage : Page
{
    readonly TextBox filter = Input("Sheet name"), report = Output();
    readonly CheckBox full = new() { Content = "All rows" };
    readonly CheckBox changes = new() { Content = "Only differences" };
    readonly TextBlock summary = Label("", 14, Accent);
    readonly ListBox list = new();
    DefinitionCheck[] layouts = [];
    Named<DefinitionCheck>? Selected => list.SelectedItem as Named<DefinitionCheck>;
    public DefinitionsPage(Shell w) : base(w)
    {
        filter.TextChanged += (_, _) => Filter(); changes.IsCheckedChanged += (_, _) => Filter();
        list.SelectionChanged += (_, _) => { if (Selected is { } s) Run(() => Inspect(s.Value)); };
        View = V("Auto,Auto,*",
            Row(Btn("Scan layouts", () => Run(Scan), true), Btn("Test values", () => Run(TestValues)), full, Btn("Open sheet", () => { if (Selected is { } s) W.Jump(s.Value.Sheet); }),
                Btn("Edit schema", () => W.OpenEditor(Selected?.Value.Sheet)), Btn("Export report", () => Run(Export))),
            summary, H("340,*", Card(V("Auto,Auto,*", filter, changes, list), 8), report));
        Run(Scan);
    }
    async Task Scan()
    {
        var ct = Begin("Checking EXH against definitions…");
        var result = await Task.Run(() => S.Excel.InstalledSheets.Order().Select(n => S.Game.CheckSheet(n, S.Lang)).ToArray(), ct);
        ct.ThrowIfCancellationRequested(); layouts = result; Filter();
        var ok = layouts.Count(c => c.Compatible);
        summary.Text = $"{ok:N0} compatible    /    {layouts.Length - ok:N0} differences    ·    {S.Game.DefinitionSource}";
        W.Status("Layout checks use each sheet’s physical header.");
    }
    void Filter()
    {
        list.ItemsSource = layouts.Where(c => (changes.IsChecked != true || !c.Compatible) && c.Sheet.Contains(filter.Text ?? "", StringComparison.OrdinalIgnoreCase))
            .Select(c => new Named<DefinitionCheck>((c.Compatible ? "✓  " : "!  ") + c.Sheet + "    " + c.Status, c)).ToArray();
    }
    async Task Inspect(DefinitionCheck c)
    {
        var ct = Begin(c.Sheet);
        var text = await Task.Run(() =>
        {
            var b = new StringBuilder($"{c.Sheet}   {c.Status}   0x{c.Fingerprint:X8}\n{c.ReleaseBranch}  {c.ReleaseCommit}\n");
            foreach (var i in c.Issues) b.AppendLine(i.ToString());
            if (c.Difference != null) b.AppendLine(JsonSerializer.Serialize(c.Difference, new JsonSerializerOptions { WriteIndented = true }));
            if (S.Excel.SheetExists(c.Sheet))
            {
                var header = S.Excel.GetHeader(c.Sheet);
                var sheet = c.Compatible ? S.Game.GetSheet(c.Sheet, S.Lang) : null;
                var names = sheet?.Fields.ToLookup(sheet.GetColumnIndex);
                b.AppendLine($"EXH variant {header.Variant}    {header.ColumnCount} columns\n");
                foreach (var f in header.Columns)
                    b.AppendLine($"{f.Index,4}   +{f.Offset:X4}    {f.ValueType,-13}  {string.Join(", ", names?[f.Index] ?? [])}");
            }
            return b.ToString();
        }, ct); ct.ThrowIfCancellationRequested(); report.Text = text;
    }
    async Task TestValues()
    {
        bool deep = full.IsChecked == true;
        var ct = Begin("Testing values…"); var source = layouts;
        var text = await Task.Run(() =>
        {
            long cells = 0, errors = 0;
            var b = new StringBuilder();
            foreach (var c in source.Where(c => c.Compatible))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var sheet = S.Game.GetSheet(c.Sheet, S.Lang);
                    Dispatcher.UIThread.Post(() => { if (!ct.IsCancellationRequested) W.Status("Testing " + c.Sheet + "…"); });
                    var fields = sheet.Fields.ToArray();
                    foreach (var key in deep ? sheet.Keys : sheet.Keys.Take(1))
                    {
                        ct.ThrowIfCancellationRequested();
                        IEnumerable<DefinedValue> entries = sheet.HasSubrows ? sheet[key].Subrows : [sheet[key]];
                        foreach (var row in deep ? entries : entries.Take(1))
                            foreach (string name in fields)
                            {
                                try { _ = row[name].Value; cells++; }
                                catch (Exception e) when (e is not OperationCanceledException) { errors++; if (errors <= 1000) b.AppendLine($"{c.Sheet}.{name}   {Error(e)}"); }
                            }
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException) { errors++; if (errors <= 1000) b.AppendLine(c.Sheet + "  " + Error(e)); }
            }
            return $"{(deep ? "All rows" : "First row per compatible sheet")}   ·   {cells:N0} values   ·   {errors} errors\n" + b;
        }, ct);
        ct.ThrowIfCancellationRequested(); report.Text = text; W.Status(text.Split('\n')[0]);
    }
    async Task Export()
    {
        if (await W.Save("layouts.json") is not string path) return;
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(layouts, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        W.Status("Saved " + path);
    }
}
