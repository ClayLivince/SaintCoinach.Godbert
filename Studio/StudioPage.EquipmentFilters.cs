using Avalonia.Platform;
using Godbert.Controls;

namespace Godbert.Studio;

sealed partial class StudioPage
{
    sealed record EquipmentGroup(int Id, string Name, int Icon, int Order, int Hand = 0);

    sealed record EquipmentIndex(Dictionary<int, int> Ids, Dictionary<int, EquipmentGroup> Groups);

    readonly ScrollViewer equipmentPanel = new() { MaxHeight = 248, IsVisible = false };
    readonly Dictionary<int, Bitmap> categoryImages = [];
    Dictionary<int, int> equipmentIds = [];
    const int Main = -2,
        Off = -3,
        Unlisted = -4;
    int? selectedCategory;
    EquipmentIndex? equipmentIndex;

    bool MatchesEquipment(Subject entry)
    {
        if (selectedCategory == null || equipmentIndex == null)
            return true;
        if (selectedCategory == Unlisted)
            return entry.Model is Xiv.EquipmentModel;
        int id = equipmentIds.GetValueOrDefault(FilterKey(entry));
        return selectedCategory is Main or Off
            ? equipmentIndex.Groups.GetValueOrDefault(id)?.Hand == selectedCategory
            : id == selectedCategory;
    }

    static int FilterKey(Subject e) => e.Model is Xiv.IHousingItem h ? h.Item?.RowId ?? 0 : e.Id;

    static EquipmentIndex IndexEquipment(Subject[] items, CancellationToken ct)
    {
        var index = new EquipmentIndex([], []);
        var primary = new Dictionary<int, HashSet<int>>();
        var secondary = new Dictionary<int, HashSet<int>>();
        var slots = new Dictionary<int, HashSet<int>>();
        void Remember(Dictionary<int, HashSet<int>> map, int key, int category)
        {
            if (!map.TryGetValue(key, out var values))
                map[key] = values = [];
            values.Add(category);
        }
        static int Single(Dictionary<int, HashSet<int>> map, int key) =>
            map.TryGetValue(key, out var values) && values.Count == 1 ? values.First() : Unlisted;
        var other = new EquipmentGroup(-1, UiText.Studio_Other, 0, int.MaxValue);
        foreach (var entry in items)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.Model is Xiv.EquipmentModel)
                continue;
            var group = other;
            try
            {
                if (
                    (entry.Model is Xiv.IHousingItem h ? h.Item : entry.Model as Xiv.Item) is { } item
                    && item.ItemUICategory is { } cat
                )
                {
                    var allowed =
                        entry.Model is Xiv.IHousingItem
                            ? []
                            : item.EquipSlotCategory!.PossibleSlots.ToArray();
                    int hand =
                        allowed.Contains(Xiv.EquipmentSlot.MainHand) ? Main
                        : allowed.Contains(Xiv.EquipmentSlot.OffHand) ? Off
                        : 0;
                    if (hand != 0)
                    {
                        Remember(primary, item.ModelMain.Value1, cat.RowId);
                        if (item.ModelSub.Value1 > 0)
                            Remember(secondary, item.ModelSub.Value1, cat.RowId);
                    }
                    else
                        foreach (var slot in allowed)
                            Remember(slots, (int)slot, cat.RowId);
                    if (!index.Groups.TryGetValue(cat.RowId, out var known))
                    {
                        var label = cat.Name.ToString();
                        if (string.IsNullOrWhiteSpace(label))
                        {
                            foreach (var lang in new[] { Language.English, Language.Japanese })
                            {
                                if (
                                    !cat.Name.TryGet(lang, out var translated)
                                    || string.IsNullOrWhiteSpace(translated)
                                )
                                    continue;
                                label = translated;
                                break;
                            }
                        }
                        group = new(
                            cat.RowId,
                            string.IsNullOrWhiteSpace(label)
                                ? string.Format(UiText.Common_CategoryNumber, cat.RowId)
                                : label,
                            cat.Icon?.Id ?? 0,
                            cat.OrderMajor * 256 + cat.OrderMinor,
                            hand
                        );
                    }
                    else
                        group = known;
                }
            }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { }
            index.Ids[FilterKey(entry)] = group.Id;
            index.Groups.TryAdd(group.Id, group);
        }
        foreach (var entry in items)
        {
            if (entry.Model is not Xiv.EquipmentModel model)
                continue;
            int w = model.Id / 10000;
            int id = model.Slot is { } slot
                ? Single(slots, (int)slot)
                : Single(primary.ContainsKey(w) ? primary : secondary, w);
            index.Ids[FilterKey(entry)] = index.Groups.ContainsKey(id) ? id : Unlisted;
        }
        return index;
    }

    void BuildEquipmentFilters(EquipmentIndex? index)
    {
        equipmentPanel.Content = null;
        var equipmentButtons = new WrapPanel { ItemSpacing = 2, LineSpacing = 2 };
        equipmentIndex = index;
        equipmentIds = index?.Ids ?? [];
        if (index == null)
        {
            selectedCategory = null;
            return;
        }
        var counts = entries.GroupBy(x => index.Ids[FilterKey(x)]).ToDictionary(g => g.Key, g => g.Count());
        var groups = index
            .Groups.Values.Where(g => counts.ContainsKey(g.Id))
            .OrderBy(g => g.Order)
            .ThenBy(g => g.Id)
            .ToArray();
        int missing = entries.Count(e => e.Model is Xiv.EquipmentModel);
        var sub = new WrapPanel
        {
            ItemSpacing = 2,
            LineSpacing = 2,
            Margin = new(0, 5, 0, 0),
        };
        equipmentPanel.Content = new StackPanel { Children = { equipmentButtons, sub } };
        equipmentPanel.IsVisible = counts.Count > 0;
        var buttons = new List<(Button Button, int? Id)>();
        int? Parent() =>
            selectedCategory is Main or Off ? selectedCategory
            : selectedCategory is int key && index.Groups.TryGetValue(key, out var g) && g.Hand != 0 ? g.Hand
            : null;
        void Paint()
        {
            int? parent = Parent();
            foreach (var (button, key) in buttons)
            {
                bool active = selectedCategory == key || key != null && key == parent;
                button.Background = active ? NavActive : Brushes.Transparent;
                button.BorderBrush = active ? Gold : Brushes.Transparent;
                if (button.Parent == sub)
                    button.IsVisible = key is int k && index.Groups[k].Hand == parent;
            }
            sub.IsVisible = parent != null;
        }
        void Add(int? key, string name, int icon, int count, bool nested = false)
        {
            Control content = CreateLabel(
                key == null ? UiText.Common_All
                    : key < 0 ? "?"
                    : key.ToString()!,
                12
            );
            if (icon > 0)
            {
                var uri = new Uri($"avares://Godbert/res/{icon:D6}.png");
                if (!categoryImages.TryGetValue(icon, out var bitmap) && AssetLoader.Exists(uri))
                {
                    using var stream = AssetLoader.Open(uri);
                    categoryImages[icon] = bitmap = new Bitmap(stream);
                }
                if (bitmap == null)
                {
                    try
                    {
                        categoryImages[icon] = bitmap = Pictures
                            .LoadIcon(ClientSession, icon, true, false, 48, Lifetime.Token)
                            .Bitmap();
                    }
                    catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
                    { }
                }
                if (bitmap != null)
                    content = new Image { Source = bitmap, Stretch = Stretch.Uniform };
            }
            var b = new Button
            {
                Content = content,
                Tag = key,
                Width = 29,
                Height = 29,
                Padding = new(1),
                BorderThickness = new(1),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(b, $"{name}  ({count:N0})");
            Avalonia.Automation.AutomationProperties.SetName(b, name);
            b.Click += (_, _) =>
            {
                selectedCategory = selectedCategory == key ? (nested ? Parent() : null) : key;
                Paint();
                Filter();
            };
            buttons.Add((b, key));
            (nested ? sub : equipmentButtons).Children.Add(b);
        }
        Add(
            null,
            category.SelectedIndex == StudioCategory.Furniture
                ? UiText.Studio_AllFurniture
                : UiText.Studio_AllEquipment,
            0,
            entries.Length
        );
        foreach (int hand in new[] { Main, Off })
        {
            int total = groups.Where(g => g.Hand == hand).Sum(g => counts[g.Id]);
            if (total > 0)
                Add(
                    hand,
                    hand == Main ? UiText.Studio_MainHand : UiText.Studio_OffHand,
                    hand == Main ? 60102 : 60110,
                    total
                );
        }
        foreach (var g in groups)
            Add(g.Id, g.Name, g.Icon, counts[g.Id], g.Hand != 0);
        if (missing > 0)
            Add(Unlisted, UiText.Studio_ModelsWithoutAnItem, 60153, missing);
        if (!buttons.Any(x => x.Id == selectedCategory))
            selectedCategory = null;
        Paint();
    }
}
