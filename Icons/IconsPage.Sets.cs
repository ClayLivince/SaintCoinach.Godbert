using Avalonia.Controls.Templates;
using Godbert.Controls;
using Godbert.Versions;

namespace Godbert.Icons;

sealed partial class IconsPage
{
    readonly ComboBox iconLanguage = new() { MinWidth = 115 };
    readonly CheckBox localized = new() { Content = UiText.Icons_LocalizedOnly };
    readonly InlineDiff diff;
    Dictionary<Language, HashSet<int>> catalog = [];
    Dictionary<string, int> additions = [];
    HashSet<string>? oldSets,
        oldIcons;
    bool indexing = true,
        onlyStars;
    int revision;
    Language SelectedLanguage => iconLanguage.SelectedItem is Language lang ? lang : ClientSession.Language;

    static string SetOf(int id) => $"{id / 1000:D3}000";

    bool IsNew(int id) => oldIcons != null && !oldIcons.Contains(id.ToString());

    static readonly IBrush Added = ColorOf("#2446CA85");

    internal int[] CatalogIds(Language language, bool localizedOnly, string? scope = null)
    {
        var local = catalog.GetValueOrDefault(language);
        var common = catalog.GetValueOrDefault(Language.None);
        int group = int.TryParse(scope, out var key) ? key / 1000 : -1;
        return ids.Where(id =>
                (group < 0 || id / 1000 == group)
                && (local?.Contains(id) == true || !localizedOnly && common?.Contains(id) == true)
            )
            .ToArray();
    }

    async Task Compare()
    {
        if (indexing)
            return;
        int ticket = ++revision;
        var before = diff.Baseline;
        var token = Lifetime.Token;
        var language = SelectedLanguage;
        bool only = localized.IsChecked == true;
        var mode = diff.Mode;
        var result = await Task.Run(
            () =>
            {
                bool incomplete = false;
                var previous =
                    before == null || before.Info.TablesOnly
                        ? null
                        : VersionStore.ReadIds(before, VersionKind.Icons, "Icon", token, out incomplete);
                var priorSets =
                    previous == null
                        ? null
                        : VersionStore.ReadIds(before!, VersionKind.IconSets, "Set", token, out _);
                var current = CatalogIds(language, only);
                var counts = current
                    .Where(id => previous != null && !previous.Contains(id.ToString()))
                    .GroupBy(SetOf)
                    .ToDictionary(g => g.Key, g => g.Count());
                var matches = mode switch
                {
                    1 => current.Where(id => previous != null && !previous.Contains(id.ToString())).ToArray(),
                    2 => current.Where(id => priorSets != null && !priorSets.Contains(SetOf(id))).ToArray(),
                    _ => current,
                };
                return (matches, previous, priorSets, counts, incomplete);
            },
            token
        );
        if (ticket != revision || token.IsCancellationRequested)
            return;
        (visibleIds, oldIcons, oldSets, additions, _) = result;
        allowed = visibleIds.ToHashSet();
        sets = visibleIds
            .Select(SetOf)
            .Distinct()
            .Where(k => Included(VersionKind.IconSets, "Set", k))
            .ToArray();
        ListSets();
        if (picked >= 0 && !allowed.Contains(picked))
            ChangeSet();
        else if (picked >= 0)
            Pick(picked);
        Filter();
        diff.Status("", result.incomplete || before?.Info.TablesOnly == true);
    }

    ContextMenu SetMenu(string? key)
    {
        var items = new List<MenuItem>();
        void Add(string title, string scope, bool high)
        {
            var action = new MenuItem { Header = title };
            action.Click += (_, _) => RunOperation(() => Export(true, resolution: high, scope: scope));
            items.Add(action);
        }
        if (key != null)
        {
            var edit = new MenuItem { Header = UiText.Icons_SetRemark };
            edit.Click += (_, _) => RunOperation(() => EditRemark(key));
            items.Add(edit);
            Add(UiText.Icons_ExportThisSet, key, false);
            Add(UiText.Icons_ExportThisSetHr1, key, true);
        }
        Add(UiText.Icons_ExportAllIcons, string.Empty, false);
        Add(UiText.Icons_ExportAllIconsHr1, string.Empty, true);
        return new ContextMenu { ItemsSource = items };
    }

    Control SetPanel()
    {
        var stars = new Button { Foreground = Muted };
        Glyph.Set(stars, "\uF005", UiText.Icons_ShowStarredSets);
        stars.Click += (_, _) =>
        {
            onlyStars = !onlyStars;
            stars.Foreground = onlyStars ? Gold : Muted;
            stars.Background = onlyStars ? NavActive : Brushes.Transparent;
            ToolTip.SetTip(stars, onlyStars ? UiText.Icons_ShowAllSets : UiText.Icons_ShowStarredSets);
            ListSets();
            Filter();
        };
        ScrollViewer.SetAllowAutoHide(groups, false);
        groups.Classes.Add("iconSets");
        groups.ItemTemplate = new FuncDataTemplate<string>(
            (key, scope) =>
            {
                if (key == null || !int.TryParse(key, out _))
                    return new Border
                    {
                        Padding = new(27, 5),
                        Background = Brushes.Transparent,
                        ContextMenu = SetMenu(null),
                        Child = CreateLabel(UiText.Icons_AllSets, 14),
                    };
                var saved = OwnerWindow.Preferences.StarredIconSets.Contains(key);
                var star = new Button();
                Glyph.Set(star, "\uF005", saved ? UiText.Icons_UnstarSet : UiText.Icons_StarSet);
                star.Content = Glyph.Symbol("\uF005", 12);
                star.Width = 18;
                star.Height = 20;
                star.IsVisible = saved;
                star.Background = Brushes.Transparent;
                star.Foreground = saved ? Gold : Muted;
                var n = additions.GetValueOrDefault(key);
                var line = GridWithColumns(
                    "18,*,Auto",
                    star,
                    CreateLabel(key, 14),
                    CreateLabel(n > 0 ? $"+{n:N0}" : "", 12, ColorOf("#77E5AC"))
                );
                line.ColumnSpacing = 4;
                var remark = Remark(key);
                var desc = CreateLabel(remark, 12, Muted);
                desc.Margin = new(22, 0, 0, 0);
                desc.TextWrapping = TextWrapping.NoWrap;
                desc.TextTrimming = TextTrimming.CharacterEllipsis;
                ToolTip.SetTip(desc, remark);
                desc.IsVisible = remark.Length > 0;
                var content = GridWithRows("20,16", line, desc);
                content.RowSpacing = 0;
                var row = new Border
                {
                    Child = content,
                    Padding = new(5, 5),
                    Background = oldSets != null && !oldSets.Contains(key) ? Added : Brushes.Transparent,
                };
                row.PointerEntered += (_, _) => star.IsVisible = true;
                row.PointerExited += (_, _) => star.IsVisible = saved;
                star.Click += (_, e) =>
                {
                    e.Handled = true;
                    if (!OwnerWindow.Preferences.StarredIconSets.Remove(key))
                        OwnerWindow.Preferences.StarredIconSets.Add(key);
                    OwnerWindow.Preferences.Save();
                    ListSets();
                    if (onlyStars)
                        Filter();
                };
                row.ContextMenu = SetMenu(key);
                return row;
            }
        );
        return CreateCard(
            GridWithRows(
                "Auto,Auto,*",
                CreateLabel(UiText.Icons_ICONSETS, 12, Accent),
                GridWithColumns("*,Auto", setSearch, stars),
                groups
            ),
            8
        );
    }

    async Task EditRemark(string key)
    {
        var input = CreateTextBox(UiText.Icons_SetRemark, Remark(key));
        var dialog = new Window
        {
            Title = string.Format(UiText.Icons_SetRemarkTitle, key),
            Width = 420,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = CanvasBg,
        };
        dialog.Content = CreateCard(
            VerticalStack(
                input,
                HorizontalStack(
                    CreateButton(UiText.Common_Save, () => dialog.Close(true), true),
                    CreateButton(UiText.Common_Cancel, () => dialog.Close(false))
                )
            )
        );
        OnEnterPressed(input, () => dialog.Close(true));
        if (!await dialog.ShowDialog<bool>(OwnerWindow))
            return;
        OwnerWindow.Preferences.Notes[(int.Parse(key) / 1000).ToString()] = input.Text?.Trim() ?? "";
        OwnerWindow.Preferences.Save();
        ListSets();
        Filter();
    }

    Task OpenPreview(int id) =>
        ShowIcon(
            id,
            hq.IsChecked == true,
            filtered,
            SelectedLanguage,
            next =>
            {
                SelectTile(next, KeyModifiers.None);
                var i = Array.IndexOf(filtered, next);
                if (i >= 0)
                    list.ScrollIntoView(i / columns);
            }
        );
}
