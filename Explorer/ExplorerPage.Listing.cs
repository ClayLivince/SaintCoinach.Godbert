using Godbert.Controls;

namespace Godbert.Explorer;

sealed partial class ExplorerPage
{
    CancellationTokenSource? listing;

    static MenuFlyout ChoiceMenu(int selected, string[] labels, Action<int> choose)
    {
        var menu = new MenuFlyout();
        foreach (var (index, label) in labels.Index())
        {
            var item = new MenuItem { Header = label };
            if (index == selected)
                item.Icon = Glyph.Symbol("\uF00C", 12);
            item.Click += (_, _) => choose(index);
            menu.Items.Add(item);
        }
        return menu;
    }

    void ConfigureListingMenus()
    {
        folders.IsVisible = grouping != FileGrouping.None;
        list.IsVisible = !folders.IsVisible;
        group.Classes.Set("accent", folders.IsVisible);
        group.Opacity = folders.IsVisible ? 1 : 0.68;
        group.Flyout = ChoiceMenu(
            (int)grouping,
            [UiText.Explorer_Ungrouped, UiText.Explorer_ByFolder, UiText.Explorer_ByType],
            index => SetGrouping((FileGrouping)index)
        );
        sort.Flyout = ChoiceMenu(
            (int)order,
            [UiText.Explorer_Ascending, UiText.Explorer_Descending, UiText.Explorer_ByType],
            index =>
            {
                order = (FileOrder)index;
                OwnerWindow.Preferences.ExplorerSort = order;
                OwnerWindow.Preferences.Save();
                ConfigureListingMenus();
                RebuildFolders(reorder: true);
            }
        );
    }

    void SetGrouping(FileGrouping value, bool selectAll = false)
    {
        grouping = value;
        var preferences = OwnerWindow.Preferences;
        preferences.FolderView = value != FileGrouping.None;
        preferences.GroupFilesByType = value == FileGrouping.Type;
        preferences.Save();
        ConfigureListingMenus();
        RebuildFolders(selectAll);
    }

    void RebuildFolders(bool selectAll = false, Asset? select = null, bool reorder = false)
    {
        listing?.Cancel();
        var source = shown;
        var mode = grouping;
        var sortOrder = order;
        if (!reorder)
            folders.Reset([]);
        if (mode != FileGrouping.None)
            list.ItemsSource = source;
        RunOperation(async () =>
        {
            using var pending = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
            listing = pending;
            var token = pending.Token;
            bool identify = mode == FileGrouping.Type || sortOrder == FileOrder.Type;
            count.Text = listingSummary;
            typeProgress.IsVisible = identify && source.Length > 0;
            typeProgress.Maximum = Math.Max(1, source.Length);
            typeProgress.Value = 0;
            void Report(int done)
            {
                if (pending != listing || token.IsCancellationRequested)
                    return;
                typeProgress.Value = done;
                count.Text = string.Format(
                    UiText.Explorer_TypeProgress,
                    done,
                    source.Length,
                    source.Length - done
                );
            }
            if (identify)
                Report(0);
            try
            {
                Asset[]? sorted = null;
                Part[]? groups = null;
                await Task.Run(
                    () =>
                    {
                        if (identify)
                        {
                            var clock = System.Diagnostics.Stopwatch.StartNew();
                            foreach (var (index, asset) in source.Index())
                            {
                                token.ThrowIfCancellationRequested();
                                if (asset.HasPlaceholder)
                                    asset.ResolveDisplayPath();
                                if (clock.ElapsedMilliseconds >= 100)
                                {
                                    var completed = index + 1;
                                    Dispatcher.UIThread.Post(() => Report(completed));
                                    clock.Restart();
                                }
                            }
                            if (source.Length > 0)
                                AssetTypeCache.For(source[0].Pack)?.Flush();
                        }
                        if (mode == FileGrouping.None)
                            sorted = FileListing.Sort(source, sortOrder);
                        else
                            groups = FileListing.Groups(source, mode, sortOrder);
                    },
                    token
                );
                token.ThrowIfCancellationRequested();
                refreshingList = true;
                try
                {
                    if (groups != null)
                    {
                        if (reorder)
                            folders.Reorder(groups);
                        else
                            folders.Reset(groups);
                        return;
                    }
                    list.ItemsSource = sorted;
                    if (picked is { } file && list.Items.Contains(file))
                    {
                        list.SelectedItem = file;
                        list.ScrollIntoView(file);
                    }
                }
                finally
                {
                    refreshingList = false;
                }
                if (selectAll)
                    list.SelectAll();
                else if (select != null && list.Items.Contains(select))
                {
                    list.SelectedItem = select;
                    list.ScrollIntoView(select);
                }
            }
            finally
            {
                if (listing == pending)
                {
                    listing = null;
                    typeProgress.IsVisible = false;
                    if (shown == source)
                        count.Text = listingSummary;
                }
            }
        });
    }
}
