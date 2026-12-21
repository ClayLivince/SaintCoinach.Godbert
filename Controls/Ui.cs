namespace Godbert.Controls;

static partial class Ui
{
    public static readonly IBrush Muted = ColorOf("#A4B4C9"),
        Accent = ColorOf("#F3D995"),
        PanelBg = ColorOf("#1C2431"),
        CanvasBg = ColorOf("#111721");

    public static TextBlock CreateLabel(string text = "", double size = 14, IBrush? brush = null) =>
        new()
        {
            Text = text,
            FontSize = size,
            Foreground = brush ?? Ink,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

    public static TextBox CreateTextBox(string placeholder = "", string? value = null) =>
        new()
        {
            PlaceholderText = placeholder,
            Text = value,
            MinWidth = 80,
        };

    public static Button CreateButton(string text, Action action, bool primary = false)
    {
        var b = new Button { Content = text, VerticalAlignment = VerticalAlignment.Center };
        if (primary)
            b.Classes.Add("accent");
        b.Click += (_, _) => action();
        return b;
    }

    public static Button CreateActionMenu(string label, params (string Label, Action Run)[] entries)
    {
        var flyout = new MenuFlyout();
        foreach (var (text, run) in entries)
        {
            var option = new MenuItem { Header = text };
            option.Click += (_, _) => run();
            flyout.Items.Add(option);
        }
        return new Button
        {
            Content = label + "  ▾",
            Flyout = flyout,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    public static StackPanel HorizontalStack(params Control[] nodes) =>
        CreateStack(Orientation.Horizontal, nodes);

    public static StackPanel VerticalStack(params Control[] nodes) =>
        CreateStack(Orientation.Vertical, nodes);

    static StackPanel CreateStack(Orientation orientation, Control[] nodes)
    {
        var p = new StackPanel { Orientation = orientation, Spacing = 8 };
        foreach (var n in nodes)
            p.Children.Add(n);
        return p;
    }

    public static Grid GridWithColumns(string columns, params Control[] nodes) =>
        CreateGrid(columns, false, nodes);

    public static Grid GridWithRows(string rows, params Control[] nodes) => CreateGrid(rows, true, nodes);

    static Grid CreateGrid(string sizes, bool vertical, Control[] nodes)
    {
        var grid = new Grid();
        if (vertical)
        {
            grid.RowDefinitions = new(sizes);
            grid.RowSpacing = 9;
        }
        else
        {
            grid.ColumnDefinitions = new(sizes);
            grid.ColumnSpacing = 10;
        }
        for (int i = 0; i < nodes.Length; i++)
        {
            if (vertical)
                Grid.SetRow(nodes[i], i);
            else
                Grid.SetColumn(nodes[i], i);
            grid.Children.Add(nodes[i]);
        }
        return grid;
    }

    public static Border CreateCard(Control child, int pad = 12) =>
        new()
        {
            Child = child,
            Background = PanelBg,
            CornerRadius = new(8),
            Padding = new(pad),
            ClipToBounds = true,
        };

    public static ComboBox CreateComboBox<T>(IEnumerable<T> items, int index = 0) =>
        new()
        {
            ItemsSource = items.ToArray(),
            SelectedIndex = index,
            MinWidth = 85,
        };

    public static TextBox CreateOutputBox() =>
        new()
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = "Cascadia Mono,Consolas,monospace",
            FontSize = 13,
        };

    public static void OnEnterPressed(TextBox box, Action action) =>
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                action();
            }
        };

    public static string SafeFileName(string s) =>
        string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).TrimEnd('.', ' ');

    public static string ErrorMessage(Exception ex) => ex.GetBaseException().Message;

    public static string Truncate(string s, int max = 200) => s.Length > max ? s[..max] + "…" : s;
}
