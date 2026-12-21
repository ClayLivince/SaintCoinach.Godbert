using Avalonia.Controls.Templates;

namespace Godbert.Explorer;

sealed record Part(
    string Title,
    Func<IEnumerable<Part>>? Children = null,
    Asset? File = null,
    string? Link = null,
    ArraySegment<Asset>? Range = null
)
{
    public static Part FromNode(AssetNode node) =>
        new(
            node.Title,
            node.Children is null ? null : () => node.Children().Select(FromNode),
            Link: node.Link
        );

    // Paths are sorted in Asset.List. Keep slices into the source array, not a control per file.
    public static IEnumerable<Part> Folders(
        Asset[] files,
        int start,
        int end,
        int offset,
        FileOrder order = FileOrder.Ascending
    )
    {
        var folders = new List<Part>();
        var leaves = new List<int>();
        for (int i = start; i < end; )
        {
            int first = i;
            string path = files[i].Path;
            int slash = path.IndexOf('/', offset);
            if (slash < 0)
            {
                leaves.Add(i++);
                continue;
            }
            if (offset == 0 && path[0] == '~')
            {
                folders.Add(
                    new(
                        string.Format(UiText.Explorer_UnknownFolders, end - i),
                        () => Folders(files, first, end, 1, order),
                        Range: new ArraySegment<Asset>(files, first, end - first)
                    )
                );
                break;
            }
            string prefix = path[..(slash + 1)];
            int lo = i + 1,
                hi = end;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (files[mid].Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    lo = mid + 1;
                else
                    hi = mid;
            }
            int last = lo;
            string title = path[offset..slash];
            if (title.StartsWith('~'))
                title = string.Format(UiText.Explorer_Hash, title[1..]);
            folders.Add(
                new(
                    $"{title}    ({last - first:N0})",
                    () => Folders(files, first, last, slash + 1, order),
                    Range: new ArraySegment<Asset>(files, first, last - first)
                )
            );
            i = last;
        }
        if (order == FileOrder.Descending)
            folders.Reverse();
        var directFiles = leaves.Select(index => files[index]);
        if (order == FileOrder.Descending)
            directFiles = directFiles.Reverse();
        else if (order == FileOrder.Type)
            directFiles = directFiles.OrderBy(FileListing.Extension, StringComparer.OrdinalIgnoreCase);
        return folders.Concat(
            directFiles.Select(asset => new Part(asset.DisplayPath[offset..], File: asset))
        );
    }
}

// Flatten only expanded rows so the ListBox keeps virtualizing deep trees.
sealed class Outline : ListBox
{
    protected override Type StyleKeyOverride => typeof(ListBox);

    sealed class Line(Part part, int depth)
    {
        public readonly Part Part = part;
        public readonly int Depth = depth;
        public bool Open;

        public override string ToString() => Part.Title;
    }

    readonly List<Line> rows = [];
    public Part? Current => (SelectedItem as Line)?.Part;

    public Outline(Action<Part> activate, bool compactFiles = false)
    {
        if (compactFiles)
            ExplorerFileRows.MakeCompact(this);
        ItemTemplate = new FuncDataTemplate<Line>(
            (line, _) =>
            {
                if (line == null)
                    return null;
                var item = line.Part;
                if (item.File is { } file)
                    return ExplorerFileRows.Label(file, line.Depth);
                var text = CreateLabel(
                    (
                        item.Children != null ? (line.Open ? "▾  " : "▸  ")
                        : item.Link != null ? "↗  "
                        : "    "
                    ) + item.Title,
                    13,
                    item.Children != null || item.Link != null ? Accent : Ink
                );
                text.Margin = new Thickness(Math.Min(240, line.Depth * 15), 0, 0, 0);
                ToolTip.SetTip(text, item.File?.Path ?? item.Title);
                return text;
            }
        );
        Tapped += (_, e) =>
        {
            if (e.Source is not Control source || source.DataContext is not Line row)
                return;
            int i = rows.IndexOf(row);
            if (i >= 0)
                Toggle(i);
        };
        KeyDown += (_, e) =>
        {
            if (SelectedItem is not Line line)
                return;
            if (
                e.Key is Key.Enter or Key.Space
                || e.Key == Key.Right && !line.Open
                || e.Key == Key.Left && line.Open
            )
            {
                Toggle(SelectedIndex);
                e.Handled = true;
            }
        };
        SelectionChanged += (_, _) =>
        {
            if (Current is { } part && (part.File != null || part.Range != null))
                activate(part);
        };
        invoke = Toggle;
        void Toggle(int index)
        {
            if (index < 0 || index >= rows.Count)
                return;
            var row = rows[index];
            if (row.Part.Children == null)
            {
                if (row.Part.Link != null)
                    activate(row.Part);
                return;
            }
            if (row.Open)
            {
                int last = index + 1;
                while (last < rows.Count && rows[last].Depth > row.Depth)
                    last++;
                rows.RemoveRange(index + 1, last - index - 1);
            }
            else
            {
                try
                {
                    var added = row.Part.Children().Select(p => new Line(p, row.Depth + 1)).ToArray();
                    rows.InsertRange(index + 1, added);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    rows.Insert(
                        index + 1,
                        new Line(
                            new Part(string.Format(UiText.Explorer_CannotReadSection, ex.Message)),
                            row.Depth + 1
                        )
                    );
                }
            }
            row.Open = !row.Open;
            ItemsSource = rows.ToArray();
            SelectedIndex = index;
            ScrollIntoView(row);
        }
    }

    readonly Action<int> invoke;

    internal void ToggleRow(int index) => invoke(index);

    public void Reorder(IEnumerable<Part> roots)
    {
        // A folder range stays stable when changing display order, even when labels repeat.
        static (string Title, int Offset) Identity(Part part) => (part.Title, part.Range?.Offset ?? -1);
        var expanded = rows.Where(line => line.Open).Select(line => Identity(line.Part)).ToHashSet();
        var selected = Current;
        rows.Clear();
        void Append(IEnumerable<Part> parts, int depth)
        {
            foreach (var part in parts)
            {
                var line = new Line(part, depth);
                rows.Add(line);
                if (part.Children != null && expanded.Contains(Identity(part)))
                {
                    line.Open = true;
                    Append(part.Children(), depth + 1);
                }
            }
        }
        Append(roots, 0);
        ItemsSource = rows.ToArray();
        if (selected == null)
            return;
        var match = rows.FirstOrDefault(line =>
            selected.File != null
                ? ReferenceEquals(selected.File, line.Part.File)
                : Identity(line.Part) == Identity(selected)
        );
        if (match != null)
        {
            SelectedItem = match;
            ScrollIntoView(match);
        }
    }

    public void Reset(IEnumerable<Part> parts)
    {
        rows.Clear();
        rows.AddRange(parts.Select(p => new Line(p, 0)));
        ItemsSource = rows.ToArray();
    }
}
