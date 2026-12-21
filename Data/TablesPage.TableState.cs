using System.Runtime.CompilerServices;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Godbert.Versions;

namespace Godbert.Data;

sealed partial class TablesPage
{
    TableViewState? resume;
    bool restoring;
    int? frozenThrough;
    HashSet<int> pins = [];
    string layoutKey = "";
    Dictionary<int, double> savedWidths = new();

    Field[] VisibleFields(Sheet model)
    {
        var fields = model.Fields.Where(f => chosen == null || chosen.Contains(f.Column));
        return (sorted.IsChecked == true ? fields.OrderBy(f => f.Offset) : fields).ToArray();
    }

    void LoadLayout(Sheet model)
    {
        ClearPins();
        grid.Columns.Clear();
        columns = [];
        layoutKey = model.Name + "/" + VersionStore.Layout(ClientSession, model.Name).Fingerprint;
        var layout = OwnerWindow.Preferences.TableLayouts.GetValueOrDefault(layoutKey);
        frozenThrough = layout?.FrozenThrough;
        pins = layout?.Pinned?.ToHashSet() ?? [];
        savedWidths = layout == null ? new() : new(layout.Widths);
        collapsed.Clear();
        if (layout != null)
            collapsed.UnionWith(layout.Folded);
        chosen = layout is { Hidden.Length: > 0 }
            ? model.Fields.Select(f => f.Column).Except(layout.Hidden).ToHashSet()
            : null;
        if (chosen?.Count == 0)
            chosen = null;
    }

    void RememberWidths()
    {
        for (int i = 0; i < grid.Columns.Count && i <= columns.Length && i < defaultWidths.Count; i++)
        {
            if (i > 0 && columns[i - 1].Folded)
                continue;
            int key = i == 0 ? -1 : columns[i - 1].Field.Column;
            double size = grid.Columns[i].Width.Value;
            if (double.IsFinite(size) && size > 0 && Math.Abs(size - defaultWidths[i]) > 0.1)
            {
                savedWidths[key] = size;
                defaultWidths[i] = size;
            }
        }
    }

    readonly List<double> defaultWidths = [];

    DataGridLength InitialWidth(int id, double fallback)
    {
        double width = savedWidths.GetValueOrDefault(id, fallback);
        defaultWidths.Add(width);
        return new DataGridLength(width);
    }

    void SaveLayout()
    {
        if (sheet == null || layoutKey.Length == 0)
            return;
        RememberWidths();
        var hidden = chosen == null ? [] : sheet.Fields.Select(f => f.Column).Except(chosen).ToArray();
        var existing = OwnerWindow.Preferences.TableLayouts.GetValueOrDefault(layoutKey);
        if (
            hidden.Length == 0
            && collapsed.Count == 0
            && savedWidths.Count == 0
            && frozenThrough == null
            && pins.Count == 0
        )
        {
            if (!OwnerWindow.Preferences.TableLayouts.Remove(layoutKey))
                return;
        }
        else
        {
            if (
                existing != null
                && existing.FrozenThrough == frozenThrough
                && pins.SetEquals(existing.Pinned ?? [])
                && hidden.SequenceEqual(existing.Hidden)
                && collapsed.SetEquals(existing.Folded)
                && savedWidths.Count == existing.Widths.Count
                && savedWidths.All(x => existing.Widths.GetValueOrDefault(x.Key) == x.Value)
            )
                return;
            OwnerWindow.Preferences.TableLayouts[layoutKey] = new(
                hidden,
                collapsed.ToArray(),
                new(savedWidths),
                frozenThrough,
                pins.Order().ToArray()
            );
        }
        OwnerWindow.Preferences.Save();
    }

    ScrollBar? FindScrollBar(Orientation direction) =>
        grid.GetVisualDescendants().OfType<ScrollBar>().FirstOrDefault(b => b.Orientation == direction);

    internal TableViewState CaptureView() =>
        new(
            query.Text ?? "",
            rawMode,
            sorted.IsChecked == true,
            offsets.IsChecked == true,
            grid.SelectedIndex,
            grid.CurrentColumn?.DisplayIndex ?? 0,
            items.Count,
            grid.Columns.Count,
            FindScrollBar(Orientation.Horizontal)?.Value ?? 0,
            FindScrollBar(Orientation.Vertical)?.Value ?? 0,
            area,
            inspect.Text ?? ""
        );

    // Avalonia DataGrid 12.1 listens to Scroll, not ValueChanged. Replay a thumb move
    // after layout so fractional offsets survive both row and column virtualization.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "OnScroll")]
    static extern void NotifyScroll(ScrollBar bar, ScrollEventType type);

    void RestoreView(TableViewState view)
    {
        var source = items;
        if (view.Selected >= 0 && view.Selected < items.Count)
            grid.SelectedIndex = view.Selected;
        if (view.Current >= 0 && view.Current < grid.Columns.Count && grid.SelectedIndex >= 0)
            grid.CurrentColumn = grid.Columns[view.Current];
        area = view.Area;
        inspect.Text = view.Value;
        Dispatcher.UIThread.Post(
            () =>
            {
                if (Lifetime.IsCancellationRequested || grid.ItemsSource != source)
                    return;
                void Set(Orientation direction, double offset)
                {
                    if (FindScrollBar(direction) is not { } bar)
                        return;
                    bar.Value = Math.Clamp(offset, bar.Minimum, bar.Maximum);
                    NotifyScroll(bar, ScrollEventType.ThumbTrack);
                }
                try
                {
                    Set(Orientation.Horizontal, view.X);
                    Set(Orientation.Vertical, view.Y);
                }
                catch (MissingMethodException)
                {
                    grid.ScrollIntoView(grid.SelectedItem, grid.CurrentColumn);
                }
                PaintArea();
            },
            DispatcherPriority.Background
        );
    }
}
