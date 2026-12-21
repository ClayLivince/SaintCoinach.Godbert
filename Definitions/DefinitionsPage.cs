using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Godbert.Controls;
using Godbert.Desktop;

namespace Godbert.Definitions;

sealed class DefinitionsPage : PageBase
{
    readonly TextBox filter = CreateTextBox(UiText.Definitions_SheetName),
        report = CreateOutputBox();
    readonly CheckBox full = new() { Content = UiText.Definitions_AllRows };
    readonly CheckBox changes = new() { Content = UiText.Definitions_OnlyDifferences };
    readonly TextBlock summary = CreateLabel("", 14, Accent);
    readonly ListBox list = new();
    DefinitionCheck[] layouts = [];
    Named<DefinitionCheck>? Selected => list.SelectedItem as Named<DefinitionCheck>;

    public DefinitionsPage(Shell w)
        : base(w)
    {
        filter.TextChanged += (_, _) => Filter();
        changes.IsCheckedChanged += (_, _) => Filter();
        list.SelectionChanged += (_, _) =>
        {
            if (Selected is { } s)
                RunOperation(() => Inspect(s.Value));
        };
        View = GridWithRows(
            "Auto,Auto,*",
            HorizontalStack(
                CreateButton(UiText.Definitions_ScanLayouts, () => RunOperation(Scan), true),
                CreateButton(UiText.Definitions_TestValues, () => RunOperation(TestValues)),
                full,
                CreateButton(
                    UiText.Common_OpenSheet,
                    () =>
                    {
                        if (Selected is { } s)
                            OwnerWindow.OpenSheet(s.Value.Sheet);
                    }
                ),
                CreateButton(UiText.Common_EditSchema, () => OwnerWindow.OpenEditor(Selected?.Value.Sheet)),
                CreateButton(UiText.Definitions_ExportReport, () => RunOperation(Export))
            ),
            summary,
            GridWithColumns(
                "340,*",
                CreateCard(GridWithRows("Auto,Auto,*", filter, changes, list), 8),
                report
            )
        );
        RunOperation(Scan);
    }

    async Task Scan()
    {
        var ct = BeginOperation(UiText.Definitions_CheckingEXHAgainstDefinitions);
        var result = await Task.Run(
            () =>
                ClientSession
                    .Excel.InstalledSheets.Order()
                    .Select(n => ClientSession.GameData.CheckSheet(n))
                    .ToArray(),
            ct
        );
        ct.ThrowIfCancellationRequested();
        layouts = result;
        Filter();
        var ok = layouts.Count(c => c.Compatible);
        summary.Text = string.Format(
            UiText.Definitions_LayoutSummary,
            ok,
            layouts.Length - ok,
            ClientSession.Game.DefinitionSource
        );
        OwnerWindow.SetStatus(UiText.Definitions_LayoutCheckHint);
    }

    void Filter()
    {
        list.ItemsSource = layouts
            .Where(c =>
                (changes.IsChecked != true || !c.Compatible)
                && c.Sheet.Contains(filter.Text ?? "", StringComparison.OrdinalIgnoreCase)
            )
            .Select(c => new Named<DefinitionCheck>(
                (c.Compatible ? "✓  " : "!  ") + c.Sheet + "    " + c.Status,
                c
            ))
            .ToArray();
    }

    async Task Inspect(DefinitionCheck c)
    {
        var ct = BeginOperation(c.Sheet);
        var text = await Task.Run(
            () =>
            {
                var b = new StringBuilder(
                    $"{c.Sheet}   {c.Status}   0x{c.Fingerprint:X8}\n{c.ReleaseBranch}  {c.ReleaseCommit}\n"
                );
                foreach (var i in c.Issues)
                    b.AppendLine(i.ToString());
                if (c.Difference != null)
                    b.AppendLine(
                        JsonSerializer.Serialize(
                            c.Difference,
                            new JsonSerializerOptions { WriteIndented = true }
                        )
                    );
                if (ClientSession.Excel.SheetExists(c.Sheet))
                {
                    var header = ClientSession.Excel.GetHeader(c.Sheet);
                    var sheet = c.Compatible ? ClientSession.GameData.GetDefinedSheet(c.Sheet) : null;
                    var names = sheet?.Fields.ToLookup(sheet.GetColumnIndex);
                    b.AppendLine(
                        string.Format(
                            UiText.Definitions_EXHVariantColumns,
                            header.Variant,
                            header.ColumnCount
                        )
                    );
                    foreach (var f in header.Columns)
                        b.AppendLine(
                            $"{f.Index, 4}   +{f.Offset:X4}    {f.ValueType, -13}  {string.Join(", ", names?[f.Index] ?? [])}"
                        );
                }
                return b.ToString();
            },
            ct
        );
        ct.ThrowIfCancellationRequested();
        report.Text = text;
    }

    async Task TestValues()
    {
        bool deep = full.IsChecked == true;
        var ct = BeginOperation(UiText.Definitions_TestingValues);
        var source = layouts;
        var text = await Task.Run(
            () =>
            {
                long cells = 0,
                    errors = 0;
                var b = new StringBuilder();
                foreach (var c in source.Where(c => c.Compatible))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var sheet = ClientSession.GameData.GetDefinedSheet(c.Sheet);
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (!ct.IsCancellationRequested)
                                OwnerWindow.SetStatus(string.Format(UiText.Definitions_Testing, c.Sheet));
                        });
                        var fields = sheet.Fields.ToArray();
                        foreach (var key in deep ? sheet.Keys : sheet.Keys.Take(1))
                        {
                            ct.ThrowIfCancellationRequested();
                            IEnumerable<DefinedValue> entries = sheet.HasSubrows
                                ? sheet[key].Subrows
                                : [sheet[key]];
                            foreach (var row in deep ? entries : entries.Take(1))
                            foreach (string name in fields)
                            {
                                try
                                {
                                    _ = row[name].Value;
                                    cells++;
                                }
                                catch (Exception e) when (e is not OperationCanceledException)
                                {
                                    errors++;
                                    if (errors <= 1000)
                                        b.AppendLine($"{c.Sheet}.{name}   {ErrorMessage(e)}");
                                }
                            }
                        }
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        errors++;
                        if (errors <= 1000)
                            b.AppendLine(c.Sheet + "  " + ErrorMessage(e));
                    }
                }
                return string.Format(
                        UiText.Definitions_ValuesErrors,
                        (deep ? UiText.Definitions_AllRows : UiText.Definitions_FirstRowPerCompatibleSheet),
                        cells,
                        errors
                    ) + b;
            },
            ct
        );
        ct.ThrowIfCancellationRequested();
        report.Text = text;
        OwnerWindow.SetStatus(text.Split('\n')[0]);
    }

    async Task Export()
    {
        if (await OwnerWindow.ChooseSavePath("layouts.json") is not string path)
            return;
        await File.WriteAllTextAsync(
            path,
            JsonSerializer.Serialize(
                layouts,
                new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                }
            )
        );
        OwnerWindow.SetStatus(string.Format(UiText.Common_FileSaved, path));
    }
}
