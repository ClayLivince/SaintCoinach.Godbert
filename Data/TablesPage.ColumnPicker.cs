using Avalonia.Controls.Templates;
using Godbert.Controls;

namespace Godbert.Data;

sealed partial class TablesPage
{
    sealed class FieldNode(string title, string path, int depth, int[] ids)
    {
        public readonly string Title = title,
            Path = path;
        public readonly int Depth = depth;
        public readonly int[] Ids = ids;
        public FieldNode[] Children = [];
        public bool Expanded;
    }

    static FieldNode[] Nodes(
        IEnumerable<(Field Field, string[] Parts)> fields,
        int depth = 0,
        string parent = ""
    )
    {
        var nodes = new List<FieldNode>();
        foreach (var group in fields.GroupBy(x => (Name: x.Parts[depth], Leaf: x.Parts.Length == depth + 1)))
        {
            string name = group.Key.Name;
            string path = parent + (depth == 0 || name.StartsWith('[') ? "" : ".") + name;
            if (group.Key.Leaf)
            {
                foreach (var (f, _) in group)
                    nodes.Add(new((f.Name.StartsWith('~') ? "~" : "") + name, path, depth, [f.Column]));
            }
            else
            {
                var children = Nodes(group, depth + 1, path);
                string kind = children[0].Title.StartsWith('[') ? "[]" : "{}";
                nodes.Add(
                    new(name + "  " + kind, path, depth, group.Select(x => x.Field.Column).ToArray())
                    {
                        Children = children,
                    }
                );
            }
        }
        return nodes.ToArray();
    }

    async Task ChooseColumns()
    {
        if (sheet is not { } model)
            return;
        var picked =
            chosen == null ? model.Fields.Select(f => f.Column).ToHashSet() : new HashSet<int>(chosen);
        var frozen = EffectivePins();
        var original = new HashSet<int>(frozen);
        var roots = Nodes(model.Fields.Select(f => (f, SheetJson.Parts(f.Name))));
        var dialog = new Window
        {
            Title = string.Format(UiText.Data_ColumnsTitle, model.Name),
            Background = CanvasBg,
            Width = 560,
            Height = 640,
            MinHeight = 300,
            MinWidth = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var find = CreateTextBox(UiText.Data_FindColumn);
        var box = new ListBox();
        var total = CreateLabel("", 13, Muted);
        var apply = CreateButton(UiText.Common_Apply, () => dialog.Close(true), true);
        var updates = new HashSet<Action>();
        HashSet<int> matches = [];
        bool searching = false;
        void Paint()
        {
            total.Text = string.Format(
                UiText.Data_VisibleAndFrozenColumns,
                picked.Count,
                model.Fields.Length,
                frozen.Count
            );
            apply.IsEnabled = picked.Count > 0;
            foreach (var update in updates.ToArray())
                update();
        }
        void Refresh()
        {
            string query = find.Text?.Trim() ?? "";
            searching = query.Length > 0;
            matches = model
                .Fields.Where(f => f.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                .Select(f => f.Column)
                .ToHashSet();
            var visible = new List<FieldNode>();
            void Add(FieldNode node)
            {
                if (!node.Ids.Any(matches.Contains))
                    return;
                visible.Add(node);
                if (node.Expanded || searching)
                    foreach (var child in node.Children)
                        Add(child);
            }
            foreach (var root in roots)
                Add(root);
            box.ItemsSource = visible;
            Paint();
        }
        box.ItemTemplate = new FuncDataTemplate<FieldNode>(
            (node, _) =>
            {
                if (node == null)
                    return null;
                bool group = node.Children.Length > 0;
                var expand = Glyph.Button(
                    node.Expanded || searching ? "\uF078" : "\uF054",
                    node.Path,
                    () =>
                    {
                        node.Expanded = !node.Expanded;
                        Refresh();
                    }
                );
                expand.IsVisible = group && !searching;
                var label = CreateLabel(node.Title, 13, group ? Gold : Ink);
                if (group && !searching)
                {
                    label.Cursor = new Cursor(StandardCursorType.Hand);
                    label.Tapped += (_, e) =>
                    {
                        e.Handled = true;
                        node.Expanded = !node.Expanded;
                        Refresh();
                    };
                }
                ToolTip.SetTip(label, node.Path);
                void Toggle(HashSet<int> set)
                {
                    if (node.Ids.All(set.Contains))
                        set.ExceptWith(node.Ids);
                    else
                        set.UnionWith(node.Ids);
                    Paint();
                }
                var eye = CreateButton("", () => Toggle(picked));
                var snow = CreateButton("", () => Toggle(frozen));
                eye.Background = snow.Background = expand.Background = Brushes.Transparent;
                void Draw(Button b, HashSet<int> set, bool visibility)
                {
                    int n = node.Ids.Count(set.Contains);
                    var hint = string.Format(
                        visibility
                            ? (n == node.Ids.Length ? UiText.Common_Hide : UiText.Data_Show)
                            : (n == node.Ids.Length ? UiText.Data_Unfreeze : UiText.Data_Freeze),
                        node.Path
                    );
                    Glyph.Set(b, visibility ? (n == 0 ? "\uF070" : "\uF06E") : "\uF2DC", hint);
                    b.Foreground = n == 0 ? Muted : Gold;
                    b.Opacity =
                        n == 0 ? .48
                        : n < node.Ids.Length ? .68
                        : 1;
                    if (n > 0 && n < node.Ids.Length)
                        ToolTip.SetTip(b, $"{hint} ({n} / {node.Ids.Length})");
                }
                void Update()
                {
                    Draw(eye, picked, true);
                    Draw(snow, frozen, false);
                }
                var line = GridWithColumns("32,*,36,36", expand, label, eye, snow);
                line.ColumnSpacing = 3;
                line.Margin = new(node.Depth * 16, 0, 0, 0);
                line.AttachedToVisualTree += (_, _) =>
                {
                    updates.Add(Update);
                    Update();
                };
                line.DetachedFromVisualTree += (_, _) => updates.Remove(Update);
                return line;
            }
        );
        void Mark(bool add)
        {
            if (add)
                picked.UnionWith(matches);
            else
                picked.ExceptWith(matches);
            Paint();
        }
        find.TextChanged += (_, _) => Refresh();
        Refresh();
        dialog.Content = CreateCard(
            GridWithRows(
                "Auto,Auto,*,Auto",
                find,
                HorizontalStack(
                    CreateButton(UiText.Data_SelectVisible, () => Mark(true)),
                    CreateButton(UiText.Data_ClearVisible, () => Mark(false)),
                    CreateButton(
                        UiText.Data_UnfreezeAll,
                        () =>
                        {
                            frozen.Clear();
                            Paint();
                        }
                    )
                ),
                box,
                GridWithColumns(
                    "*,Auto,Auto",
                    total,
                    apply,
                    CreateButton(UiText.Common_Cancel, () => dialog.Close(false))
                )
            )
        );
        if (await dialog.ShowDialog<bool>(OwnerWindow) && sheet == model)
        {
            if (!original.SetEquals(frozen))
            {
                pins = frozen;
                frozenThrough = null;
            }
            await ApplyColumns(model, picked);
        }
    }
}
