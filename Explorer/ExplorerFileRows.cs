using Avalonia.Styling;

namespace Godbert.Explorer;

static class ExplorerFileRows
{
    static readonly SemaphoreSlim headerReads = new(2);

    public static void MakeCompact(ListBox list)
    {
        list.Styles.Add(
            new Style(selector => selector.OfType<ListBoxItem>())
            {
                Setters =
                {
                    new Setter(Layoutable.MinHeightProperty, 0d),
                    new Setter(Layoutable.HeightProperty, 26d),
                    new Setter(ListBoxItem.PaddingProperty, new Thickness(7, 0)),
                    new Setter(ListBoxItem.VerticalContentAlignmentProperty, VerticalAlignment.Center),
                },
            }
        );
    }

    public static TextBlock Label(Asset file, int? depth = null)
    {
        var label = CreateLabel("", 13);
        if (depth is int indent)
            label.Margin = new Thickness(Math.Min(240, indent * 15) + 14, 0, 0, 0);

        void Show(string path)
        {
            label.Text = depth == null ? path : Path.GetFileName(path);
            ToolTip.SetTip(label, path);
        }

        Show(file.DisplayPath);
        if (!file.HasPlaceholder)
            return label;

        // Virtualized rows can disappear while queued. Only probe entries still on screen.
        label.Loaded += async (_, _) =>
        {
            await headerReads.WaitAsync();
            try
            {
                if (!label.IsLoaded)
                    return;
                var path = await Task.Run(() => file.ResolveDisplayPath());
                if (label.IsLoaded)
                    Show(path);
            }
            finally
            {
                headerReads.Release();
            }
        };
        return label;
    }
}
