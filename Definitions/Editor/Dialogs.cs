using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SaintCoinach.Schema.Editing;
using SaintCoinach.Schema.Model;

namespace Godbert.Definitions.Editor;

/// <summary>Small modal dialogs, built in code: they are forms, not views of the model.</summary>
internal static class Dialogs
{
    public static readonly IBrush Good = new SolidColorBrush(Color.FromRgb(0x43, 0xA0, 0x47));
    public static readonly IBrush Bad = new SolidColorBrush(Color.FromRgb(0xE5, 0x39, 0x35));

    public static Window Frame(string title, Control content, double width = 460)
    {
        var w = new Window
        {
            Title = title,
            Width = width,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new Border { Padding = new Thickness(14), Child = content },
        };
        return w;
    }

    public static TextBlock Label(string text, bool hint = false) =>
        new()
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            FontSize = hint ? 11 : 13,
            Opacity = hint ? 0.65 : 1,
            Margin = new Thickness(0, 4, 0, 2),
        };

    /// <summary>OK / Cancel row; OK closes with true when <paramref name="canClose"/> allows.</summary>
    public static StackPanel Buttons(Window w, Func<bool> canClose, out Button ok)
    {
        var okButton = new Button
        {
            Content = "OK",
            IsDefault = true,
            MinWidth = 80,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        var cancel = new Button
        {
            Content = "Cancel",
            IsCancel = true,
            MinWidth = 80,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        okButton.Click += (_, _) =>
        {
            if (canClose())
                w.Close(true);
        };
        cancel.Click += (_, _) => w.Close(false);
        ok = okButton;
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 12, 0, 0),
            Children = { okButton, cancel },
        };
    }

    public static TextBlock Mark() =>
        new()
        {
            FontWeight = FontWeight.Bold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
        };

    public static void SetMark(TextBlock mark, bool ok)
    {
        mark.Text = ok ? "✓" : "✗";
        mark.Foreground = ok ? Good : Bad;
    }

    public static int Int(TextBox box, int fallback = -1) =>
        int.TryParse(box.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n
            : fallback;

    // ---------- a name ----------

    public static async Task<string?> AskName(
        Window owner,
        string title,
        string prompt,
        string initial,
        bool allowEmpty = false
    )
    {
        var box = new TextBox { Text = initial };
        var panel = new StackPanel { Spacing = 4 };
        var w = Frame(title, panel, 380);
        panel.Children.Add(Label(prompt));
        panel.Children.Add(box);
        panel.Children.Add(Buttons(w, () => allowEmpty || !string.IsNullOrWhiteSpace(box.Text), out _));
        w.Opened += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        return await w.ShowDialog<bool>(owner) ? (box.Text ?? "").Trim() : null;
    }
}

/// <summary>What the "New object" dialog decided.</summary>
internal sealed record NewObjectChoice(string Name, bool Array, int Count, int Stride, bool Contiguous);

internal static class NewObjectDialog
{
    /// <param name="fromArrays">The selection is whole arrays of one count: an array of objects is made from them as they are.</param>
    /// <param name="check">Problem with (count, stride, contiguous), or null.</param>
    public static async Task<NewObjectChoice?> Show(
        Window owner,
        string suggestedName,
        IReadOnlyList<string> columnsText,
        int? fromArrays,
        int span,
        Func<int, int, bool, string?> check,
        Func<int, bool, int> detect,
        Func<string, string?> checkName
    )
    {
        var name = new TextBox { Text = suggestedName, PlaceholderText = "object name" };
        var isArray = new CheckBox
        {
            Content = "Array of objects (the pattern repeats in the following columns)",
        };
        var count = new TextBox { Width = 70 };
        var stride = new TextBox { Width = 70, Text = span.ToString(CultureInfo.InvariantCulture) };
        var interleaved = new RadioButton
        {
            GroupName = "mode",
            Content = "Stride: one object after another, every",
            IsChecked = true,
        };
        var contiguous = new RadioButton
        {
            GroupName = "mode",
            Content = "Contiguous: each property's elements side by side",
        };
        var countMark = Dialogs.Mark();
        var strideMark = Dialogs.Mark();
        var message = Dialogs.Label("", hint: true);

        var panel = new StackPanel { Spacing = 4 };
        var w = Dialogs.Frame("New object", panel, 520);
        panel.Children.Add(Dialogs.Label("Name"));
        panel.Children.Add(name);
        panel.Children.Add(
            Dialogs.Label("Properties (the selected columns): " + string.Join(", ", columnsText), hint: true)
        );
        var conflict = Dialogs.Label("");
        conflict.Foreground = Dialogs.Bad;
        panel.Children.Add(conflict);
        panel.Children.Add(isArray);
        var options = new StackPanel { Spacing = 4, Margin = new Thickness(22, 0, 0, 0) };
        if (fromArrays is { } n)
        {
            isArray.Content = $"Array of objects made of the selected arrays ({n} elements each)";
        }
        else
        {
            options.Children.Add(
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = "Number of objects",
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(0, 0, 8, 0),
                        },
                        count,
                        countMark,
                    },
                }
            );
            options.Children.Add(
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        interleaved,
                        stride,
                        new TextBlock
                        {
                            Text = "columns",
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(6, 0, 0, 0),
                        },
                        strideMark,
                    },
                }
            );
            options.Children.Add(contiguous);
            options.Children.Add(
                Dialogs.Label(
                    "Stride: Item, Hq, Item, Hq … · Contiguous: Item, Item …, then Hq, Hq …",
                    hint: true
                )
            );
            options.Children.Add(message);
        }
        panel.Children.Add(options);
        panel.Children.Add(Dialogs.Buttons(w, () => Validate(final: true), out _));

        // what fits best: the longer of the two patterns; tick "array" if the selection repeats
        if (fromArrays is { } fixedCount)
            isArray.IsChecked = true;
        else
        {
            var byStride = detect(span, false);
            var side = detect(span, true);
            var useSide = side > byStride;
            contiguous.IsChecked = useSide;
            interleaved.IsChecked = !useSide;
            var best = Math.Max(byStride, side);
            count.Text = Math.Max(2, best).ToString(CultureInfo.InvariantCulture);
            isArray.IsChecked = best >= 2;
        }

        bool Validate(bool final = false)
        {
            var problemName = checkName(name.Text?.Trim() ?? "");
            conflict.Text = problemName;
            conflict.IsVisible = problemName != null && (final || !string.IsNullOrWhiteSpace(name.Text));
            if (problemName != null)
                return false;
            options.IsEnabled = isArray.IsChecked == true;
            if (fromArrays != null || isArray.IsChecked != true)
            {
                message.Text = "";
                return true;
            }
            stride.IsEnabled = interleaved.IsChecked == true;
            var c = Dialogs.Int(count);
            var s = interleaved.IsChecked == true ? Dialogs.Int(stride) : 1;
            var problem =
                c < 2 ? "an array needs at least 2 objects" : check(c, s, contiguous.IsChecked == true);
            // the stride is right if the first two objects fit; the count if all of them do
            Dialogs.SetMark(countMark, problem == null);
            Dialogs.SetMark(strideMark, s >= 1 && check(2, s, false) == null);
            strideMark.IsVisible = interleaved.IsChecked == true;
            message.Text = problem == null ? "Pattern matches." : "✗ " + problem;
            message.Foreground = problem == null ? Dialogs.Good : Dialogs.Bad;
            return problem == null;
        }

        foreach (var box in new[] { name, count, stride })
            box.TextChanged += (_, _) => Validate();
        isArray.IsCheckedChanged += (_, _) => Validate();
        interleaved.IsCheckedChanged += (_, _) =>
        {
            // switching mode: suggest the count that pattern allows
            if (fromArrays == null)
                count.Text = Math.Max(2, detect(Dialogs.Int(stride, span), contiguous.IsChecked == true))
                    .ToString(CultureInfo.InvariantCulture);
            Validate();
        };
        w.Opened += (_, _) =>
        {
            Validate();
            name.Focus();
            name.SelectAll();
        };

        if (!await w.ShowDialog<bool>(owner))
            return null;
        return new NewObjectChoice(
            name.Text!.Trim(),
            isArray.IsChecked == true,
            Dialogs.Int(count),
            Dialogs.Int(stride, 1),
            contiguous.IsChecked == true
        );
    }
}

/// <summary>What the "New array" dialog decided.</summary>
internal sealed record NewArrayChoice(string Name, int Count, int Stride);

internal static class NewArrayDialog
{
    /// <param name="stack">The selection is whole arrays: they are stacked, only a name is asked.</param>
    public static async Task<NewArrayChoice?> Show(
        Window owner,
        string suggestedName,
        int start,
        int initialCount,
        int initialStride,
        bool stack,
        Func<int, int, string?> check,
        Func<int, int> detect
    )
    {
        var name = new TextBox { Text = suggestedName, PlaceholderText = "array name" };
        var count = new TextBox { Width = 70, Text = initialCount.ToString(CultureInfo.InvariantCulture) };
        var stride = new TextBox { Width = 70, Text = initialStride.ToString(CultureInfo.InvariantCulture) };
        var countMark = Dialogs.Mark();
        var strideMark = Dialogs.Mark();
        var message = Dialogs.Label("", hint: true);
        var panel = new StackPanel { Spacing = 4 };
        var w = Dialogs.Frame("New array", panel, 440);
        panel.Children.Add(Dialogs.Label("Name"));
        panel.Children.Add(name);
        if (stack)
            panel.Children.Add(
                Dialogs.Label("The selected arrays become one array with one more dimension.", hint: true)
            );
        else
        {
            panel.Children.Add(
                Dialogs.Label(
                    $"From column {start}: Name[0] is column {start}, Name[1] is {start} + stride, ...",
                    hint: true
                )
            );
            panel.Children.Add(
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = "Length",
                            Width = 60,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                        count,
                        countMark,
                    },
                }
            );
            panel.Children.Add(
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = "Stride",
                            Width = 60,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                        stride,
                        strideMark,
                    },
                }
            );
            var auto = new Button { Content = "Longest that fits", Margin = new Thickness(60, 2, 0, 0) };
            auto.Click += (_, _) =>
                count.Text = Math.Max(2, detect(Math.Max(1, Dialogs.Int(stride, 1))))
                    .ToString(CultureInfo.InvariantCulture);
            panel.Children.Add(auto);
            panel.Children.Add(message);
        }
        panel.Children.Add(Dialogs.Buttons(w, () => Validate(), out _));

        bool Validate()
        {
            if (string.IsNullOrWhiteSpace(name.Text))
                return false;
            if (stack)
                return true;
            var c = Dialogs.Int(count);
            var s = Dialogs.Int(stride);
            var problem = check(c, s);
            Dialogs.SetMark(strideMark, s >= 1 && (problem == null || check(2, s) == null));
            Dialogs.SetMark(countMark, problem == null);
            message.Text = problem == null ? "Columns match." : "✗ " + problem;
            message.Foreground = problem == null ? Dialogs.Good : Dialogs.Bad;
            return problem == null;
        }

        foreach (var box in new[] { name, count, stride })
            box.TextChanged += (_, _) => Validate();
        w.Opened += (_, _) =>
        {
            Validate();
            name.Focus();
            name.SelectAll();
        };
        if (!await w.ShowDialog<bool>(owner))
            return null;
        return new NewArrayChoice(name.Text!.Trim(), Dialogs.Int(count), Dialogs.Int(stride, 1));
    }
}

internal static class ConverterDialog
{
    private static readonly string[] Kinds =
    [
        "none",
        "link",
        "cond",
        "icon",
        "color",
        "modelId",
        "quad",
        "byte4",
        "generic",
        "tomestone",
    ];

    /// <summary>Returns the converter as text (ConverterText form), "" for none, or null if cancelled.</summary>
    public static async Task<string?> Show(
        Window owner,
        ConverterInfo current,
        IReadOnlyList<string> sheets,
        IReadOnlyList<string> switchColumns,
        Func<string, IReadOnlyList<(long Value, int Count)>>? valuesOf = null
    )
    {
        var kind = new ComboBox { ItemsSource = Kinds, HorizontalAlignment = HorizontalAlignment.Stretch };
        kind.SelectedItem = current.Kind switch
        {
            ConverterKind.Link => "link",
            ConverterKind.Conditional => "cond",
            ConverterKind.ModelId => "modelId",
            ConverterKind.None => "none",
            _ => current.Kind.ToString().ToLowerInvariant(),
        };

        // link: chosen sheets in order, picked from a filtered list
        var chosen = new List<string>(current.Kind == ConverterKind.Link ? current.Targets : []);
        Action revalidate = () => { };
        var chosenText = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
        var filter = new TextBox { PlaceholderText = "filter sheets" };
        var list = new ListBox { Height = 220 };
        void RefreshList()
        {
            var f = filter.Text?.Trim() ?? "";
            list.ItemsSource = sheets
                .Where(s => f.Length == 0 || s.Contains(f, StringComparison.OrdinalIgnoreCase))
                .Take(400)
                .ToList();
            chosenText.Text = chosen.Count == 0 ? "(no sheet chosen)" : string.Join(" → ", chosen);
        }
        filter.TextChanged += (_, _) => RefreshList();
        var add = new Button { Content = "Add" };
        var remove = new Button { Content = "Remove last" };
        add.Click += (_, _) =>
        {
            if (list.SelectedItem is string s && !chosen.Contains(s))
                chosen.Add(s);
            RefreshList();
            revalidate();
        };
        list.DoubleTapped += (_, _) =>
        {
            if (list.SelectedItem is string s && !chosen.Contains(s))
                chosen.Add(s);
            RefreshList();
            revalidate();
        };
        remove.Click += (_, _) =>
        {
            if (chosen.Count > 0)
                chosen.RemoveAt(chosen.Count - 1);
            RefreshList();
            revalidate();
        };
        var linkPanel = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                Dialogs.Label("Links to (first sheet that has the key wins):", hint: true),
                chosenText,
                filter,
                list,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children = { add, remove },
                },
            },
        };

        // cond: the switch column, then one row per case: value → sheet(s)
        var known = sheets.ToHashSet(StringComparer.Ordinal);
        var sw = new ComboBox
        {
            ItemsSource = switchColumns,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        if (current.Kind == ConverterKind.Conditional)
            sw.SelectedItem = switchColumns.FirstOrDefault(c => c == current.SwitchColumn);
        var valuesHint = Dialogs.Label("", hint: true);
        valuesHint.TextWrapping = TextWrapping.Wrap;
        // room on the right for the scroll bar, so it never covers the ✓ and × of a row
        var caseRows = new StackPanel { Spacing = 3, Margin = new Thickness(0, 0, 18, 0) };
        var cases = new List<CaseRow>();
        void AddCase(string value, string targets, string key = "", string project = "")
        {
            var row = new CaseRow(value, targets, key, project, sheets);
            row.Changed += () => revalidate();
            row.Removed += () =>
            {
                cases.Remove(row);
                caseRows.Children.Remove(row.View);
                revalidate();
            };
            cases.Add(row);
            caseRows.Children.Add(row.View);
        }
        if (current.Kind == ConverterKind.Conditional)
            foreach (var c in current.Cases.OrderBy(c => c.Value == -1 ? int.MaxValue : c.Value))
                AddCase(
                    c.Value.ToString(CultureInfo.InvariantCulture),
                    string.Join('/', c.Targets),
                    c.KeyColumn ?? "",
                    c.ProjectColumn ?? ""
                );
        var addCase = new Button { Content = "Add case" };
        addCase.Click += (_, _) =>
        {
            AddCase("", "");
            revalidate();
        };
        var addMissing = new Button { Content = "Add the values found in the data" };
        addMissing.Click += (_, _) =>
        {
            if (sw.SelectedItem is not string column || valuesOf == null)
                return;
            var have = cases.Select(c => c.Value.Text?.Trim()).ToHashSet();
            foreach (var (value, _) in valuesOf(column).OrderBy(v => v.Value))
                if (value != 0 && have.Add(value.ToString(CultureInfo.InvariantCulture)))
                    AddCase(value.ToString(CultureInfo.InvariantCulture), "");
            revalidate();
        };
        void ShowValues()
        {
            if (sw.SelectedItem is not string column || valuesOf == null)
            {
                valuesHint.Text = "";
                return;
            }
            var values = valuesOf(column);
            valuesHint.Text =
                values.Count == 0
                    ? "No numeric values found in the data for this column."
                    : "In the data: "
                        + string.Join(", ", values.Take(24).Select(v => $"{v.Value} ×{v.Count}"))
                        + (values.Count > 24 ? $" … ({values.Count} values)" : "");
        }
        var condPanel = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                Dialogs.Label("Switch column (its value picks the sheet):", hint: true),
                sw,
                valuesHint,
                CaseRow.Header(),
                new ScrollViewer { MaxHeight = 300, Content = caseRows },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children = { addCase, addMissing },
                },
                Dialogs.Label(
                    "Value -1 = any other value. Several sheets: A/B (first that has the key). "
                        + "Key column: look up the value in this target column; show column: the target column to display.",
                    hint: true
                ),
            },
        };
        ((TextBlock)condPanel.Children[^1]).TextWrapping = TextWrapping.Wrap;

        var preview = Dialogs.Label("", hint: true);
        var panel = new StackPanel { Spacing = 4 };
        var w = Dialogs.Frame("Converter", panel, 640);
        panel.Children.Add(Dialogs.Label("Kind"));
        panel.Children.Add(kind);
        panel.Children.Add(linkPanel);
        panel.Children.Add(condPanel);
        panel.Children.Add(preview);
        string? result = null;
        panel.Children.Add(Dialogs.Buttons(w, () => Validate(), out _));

        string Text() =>
            (kind.SelectedItem as string) switch
            {
                "none" or null => "",
                "link" => chosen.Count == 0 ? "link()" : $"link({string.Join('/', chosen)})",
                "cond" => $"cond({sw.SelectedItem}:" + string.Join(';', cases.Select(c => c.Text())) + ")",
                var k => k,
            };

        bool Validate()
        {
            var k = kind.SelectedItem as string;
            linkPanel.IsVisible = k == "link";
            condPanel.IsVisible = k == "cond";
            var text = Text();
            string? caseError = null;
            if (k == "cond")
            {
                var seen = new HashSet<string>();
                foreach (var c in cases)
                    if (c.Check(known, seen) is { } e && caseError == null)
                        caseError = e;
                if (cases.Count == 0)
                    caseError = "add at least one case";
            }
            var parses = ConverterText.TryParse(text, out var parsed, out var error);
            var ok = caseError == null && parses && (k != "link" || chosen.Count > 0);
            preview.Text = ok
                ? $"✓ {(text.Length == 0 ? "no converter" : ConverterText.Describe(parsed, sw.SelectedItem as string))}"
                : $"✗ {caseError ?? error ?? (k == "link" ? "choose a sheet" : "choose the switch column")}";
            preview.Foreground = ok ? Dialogs.Good : Dialogs.Bad;
            result = ok ? text : null;
            return ok;
        }

        revalidate = () => Validate();
        kind.SelectionChanged += (_, _) => Validate();
        sw.SelectionChanged += (_, _) =>
        {
            ShowValues();
            Validate();
        };
        ShowValues();
        RefreshList();
        w.Opened += (_, _) => Validate();
        return await w.ShowDialog<bool>(owner) ? result : null;
    }
}

/// <summary>One case of a conditional link in the converter dialog: value → sheet(s), with optional key and show columns.</summary>
internal sealed class CaseRow
{
    private const double ValueWidth = 70,
        KeyWidth = 100;

    public TextBox Value { get; }
    private readonly AutoCompleteBox _targets;
    private readonly TextBox _key,
        _project;
    private readonly TextBlock _mark = new() { Width = 18, VerticalAlignment = VerticalAlignment.Center };

    public Control View { get; }
    public event Action? Changed;
    public event Action? Removed;

    public CaseRow(string value, string targets, string key, string project, IReadOnlyList<string> sheets)
    {
        Value = new TextBox
        {
            Width = ValueWidth,
            Text = value,
            PlaceholderText = "value",
        };
        _targets = new AutoCompleteBox
        {
            ItemsSource = sheets,
            Text = targets,
            PlaceholderText = "sheet (A/B for several)",
            MinimumPrefixLength = 1,
            FilterMode = AutoCompleteFilterMode.Custom,
            // complete the part after the last '/', keep what comes before it
            TextFilter = (search, item) =>
                item != null && item.Contains(LastPart(search), StringComparison.OrdinalIgnoreCase),
            TextSelector = (search, item) =>
                search != null && search.Contains('/')
                    ? search[..(search.LastIndexOf('/') + 1)] + item
                    : item ?? "",
        };
        _key = new TextBox
        {
            Width = KeyWidth,
            Text = key,
            PlaceholderText = "key column",
        };
        _project = new TextBox
        {
            Width = KeyWidth,
            Text = project,
            PlaceholderText = "show column",
        };
        var remove = new Button { Content = "×", Padding = new Thickness(6, 0) };
        remove.Click += (_, _) => Removed?.Invoke();
        Value.TextChanged += (_, _) => Changed?.Invoke();
        _targets.TextChanged += (_, _) => Changed?.Invoke();
        _key.TextChanged += (_, _) => Changed?.Invoke();
        _project.TextChanged += (_, _) => Changed?.Invoke();
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto,Auto,Auto"),
            ColumnSpacing = 4,
        };
        void Put(Control c, int column)
        {
            Grid.SetColumn(c, column);
            grid.Children.Add(c);
        }
        Put(Value, 0);
        Put(new TextBlock { Text = "→", VerticalAlignment = VerticalAlignment.Center }, 1);
        Put(_targets, 2);
        Put(_key, 3);
        Put(_project, 4);
        Put(_mark, 5);
        Put(remove, 6);
        View = grid;
    }

    public static Control Header()
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto,Auto,Auto"),
            ColumnSpacing = 4,
        };
        void Put(string text, int column, double width = double.NaN)
        {
            var t = Dialogs.Label(text, hint: true);
            t.Width = width;
            Grid.SetColumn(t, column);
            grid.Children.Add(t);
        }
        Put("value", 0, ValueWidth);
        Put(" ", 1);
        Put("maps to sheet", 2);
        Put("key column", 3, KeyWidth);
        Put("show column", 4, KeyWidth);
        Put("", 5, 18);
        Put("", 6, 24);
        return grid;
    }

    private static string LastPart(string? text) =>
        text == null ? "" : text[(text.LastIndexOf('/') + 1)..].Trim();

    private string[] Targets =>
        (_targets.Text ?? "").Split(
            '/',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
        );

    public string Text()
    {
        var text = $"{Value.Text?.Trim()}={string.Join('/', Targets)}";
        if (!string.IsNullOrWhiteSpace(_key.Text))
            text += $",key={_key.Text.Trim()}";
        if (!string.IsNullOrWhiteSpace(_project.Text))
            text += $",project={_project.Text.Trim()}";
        return text;
    }

    /// <summary>Marks the row ✓ or ✗ and returns what is wrong, if anything.</summary>
    public string? Check(IReadOnlySet<string> knownSheets, HashSet<string> seenValues)
    {
        var v = Value.Text?.Trim() ?? "";
        string? error = null;
        if (!int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            error = $"'{v}' is not a number";
        else if (v != "-1" && !seenValues.Add(v))
            error = $"value {v} appears twice";
        else if (Targets.Length == 0)
            error = $"value {v}: choose a sheet";
        else if (Targets.FirstOrDefault(t => !knownSheets.Contains(t)) is { } unknown)
            error = $"value {v}: there is no sheet '{unknown}'";
        _mark.Text = error == null ? "✓" : "✗";
        _mark.Foreground = error == null ? Dialogs.Good : Dialogs.Bad;
        ToolTip.SetTip(_mark, error);
        return error;
    }
}
