using Godbert.Controls;
using Godbert.Data;
using Godbert.Explorer;
using Godbert.Icons;
using Godbert.Maps;
using Godbert.Studio;
using Godbert.Versions;

namespace Godbert.Desktop;

sealed partial class Shell
{
    internal readonly ContentControl Comparison = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Right,
    };
    readonly Dictionary<PageId, (string Caption, string Symbol)> navigationItems = new()
    {
        [PageId.Data] = (UiText.Shell_Data, "\uF0CE"),
        [PageId.Icons] = (UiText.Common_Icons, "\uF03E"),
        [PageId.Sounds] = (UiText.Sounds_Title, "\uF001"),
        [PageId.Maps] = (UiText.Common_Maps, "\uF279"),
        [PageId.Studio] = (UiText.Shell_Studio, "\uF1B2"),
        [PageId.Explorer] = (UiText.Shell_Explorer, "\uF07C"),
        [PageId.Definitions] = (UiText.Common_Definitions, "\uF121"),
        [PageId.Workspace] = (UiText.Shell_Workspace, "\uF013"),
        [PageId.Review] = (UiText.Shell_ReviewCenter, "\uF0AE"),
        [PageId.Versions] = (UiText.Common_Versions, "\uF1DA"),
    };

    sealed record Route(
        PageId Id,
        string? Target,
        int? Key,
        Asset? Asset,
        VersionKey? Focus,
        VersionSelection? Filter,
        TableViewState? View = null
    );

    sealed record SavedPage(Route Route, PageBase Page, object? Comparison, object? Tools, string? Status);

    readonly Dictionary<PageId, SavedPage> savedPages = [];

    void ClearPages()
    {
        foreach (var entry in savedPages.Values)
            entry.Page.Dispose();
        savedPages.Clear();
    }

    readonly Stack<Route> history = [],
        future = [];
    Route? route;

    Route Capture()
    {
        var here = route!;
        if (current is TablesPage t)
        {
            var (name, key) = t.Location;
            return here with { Target = name, Key = key, View = t.CaptureView() };
        }
        if (current is StudioPage studio && here.Target == null)
            return here with { Focus = studio.Location };
        if (current is IconsPage icons && icons.SelectedIcon >= 0)
            return here with { Target = icons.SelectedIcon.ToString() };
        if (current is MapsPage maps)
            return here with { Key = maps.CurrentKey };
        if (current is ExplorerPage files && files.CurrentPath is { } path)
            return here with { Target = path };
        return here;
    }

    void ResetHistory()
    {
        history.Clear();
        future.Clear();
        route = null;
    }

    void NavigateHistory(int step)
    {
        if (opening)
            return;
        if (current is ExplorerPage explorer && explorer.TravelReference(step))
            return;
        if ((step < 0 ? history : future).TryPeek(out var to))
            Navigate(to.Id, to.Target, to.Key, to.Asset, to.Focus, to.Filter, step);
    }

    internal void UpdateArrows()
    {
        back.IsEnabled = history.Count > 0 || current is ExplorerPage { CanBack: true };
        forward.IsEnabled = future.Count > 0 || current is ExplorerPage { CanForward: true };
    }

    static Button CompactSelector(ComboBox selector, string symbol, string label)
    {
        var button = new Button();
        Glyph.Set(button, symbol, label);
        button.Bind(IsEnabledProperty, selector.GetObservable(IsEnabledProperty));
        void UpdateHint() =>
            ToolTip.SetTip(
                button,
                selector.SelectedItem == null ? label : $"{label} \u00B7 {selector.SelectedItem}"
            );
        selector.SelectionChanged += (_, _) => UpdateHint();
        UpdateHint();
        var options = new StackPanel
        {
            Spacing = 3,
            MinWidth = 160,
            MaxWidth = 360,
        };
        var flyout = new Flyout
        {
            Placement = PlacementMode.Right,
            Content = new ScrollViewer { MaxHeight = 360, Content = options },
        };
        flyout.Opening += (_, _) =>
        {
            options.Children.Clear();
            foreach (var item in selector.Items)
            {
                if (item == null)
                    continue;
                var option = CreateButton(
                    item.ToString() ?? "",
                    () =>
                    {
                        flyout.Hide();
                        selector.SelectedItem = item;
                    },
                    Equals(selector.SelectedItem, item)
                );
                option.HorizontalAlignment = HorizontalAlignment.Stretch;
                option.HorizontalContentAlignment = HorizontalAlignment.Left;
                options.Children.Add(option);
            }
            if (options.Children.Count == 0)
                options.Children.Add(CreateLabel(UiText.Shell_AddInWorkspace));
        };
        button.Flyout = flyout;
        return button;
    }

    internal void RefreshSidebarVisibility()
    {
        menu[PageId.Review].IsVisible = Preferences.ShowReviewCenter;
        menu[PageId.Definitions].IsVisible = Preferences.ShowDefinitions;
    }

    Grid LayoutShell(Grid body)
    {
        using var stream = typeof(Shell).Assembly.GetManifestResourceStream("Godbert.ico")!;
        Icon = new WindowIcon(stream);
        stream.Position = 0;
        var logo = new Image
        {
            Source = new Bitmap(stream),
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var word = CreateLabel(UiText.Shell_Godbert, 23, Gold);
        word.HorizontalAlignment = HorizontalAlignment.Center;
        var brand = VerticalStack(logo, word);
        brand.Margin = new(0, 0, 0, 10);
        nav.Spacing = 4;
        foreach (var id in navigationItems.Keys)
        {
            var button = CreateButton("", () => Navigate(id, sidebar: true));
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.Height = 39;
            button.Padding = new(6, 0);
            ToolTip.SetTip(button, navigationItems[id].Caption);
            Avalonia.Automation.AutomationProperties.SetName(button, navigationItems[id].Caption);
            menu.Add(id, button);
            nav.Children.Add(button);
        }
        RefreshSidebarVisibility();
        var selectors = VerticalStack(
            CreateLabel(UiText.Shell_GAMECLIENT, 11, Muted),
            clients,
            CreateLabel(UiText.Shell_LANGUAGE, 11, Muted),
            languages
        );
        var compactSelectors = VerticalStack(
            CompactSelector(clients, "\uF24D", UiText.Shell_GAMECLIENT),
            CompactSelector(languages, "\uF1AB", UiText.Shell_LANGUAGE)
        );
        compactSelectors.HorizontalAlignment = HorizontalAlignment.Center;
        var spawn = Glyph.Button("\uF2D2", UiText.Shell_NewWindow, () => new Shell().Show());
        var toggle = new Button();
        var stamp = typeof(Shell)
            .Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>()
            .Single(x => x.Key == "GodbertBuilt")
            .Value!;
        var version = CreateLabel(stamp, 12, Muted);
        ToolTip.SetTip(
            version,
            string.Format(
                UiText.Shell_BuildTimestamp,
                stamp[..2],
                stamp[2..4],
                stamp[4..6],
                stamp[7..9],
                stamp[9..]
            )
        );
        var buttons = HorizontalStack(spawn, ThemeButton(), toggle);
        var left = CreateCard(
            GridWithRows(
                "Auto,*,Auto",
                brand,
                new ScrollViewer { Content = nav },
                VerticalStack(selectors, compactSelectors, buttons, version)
            ),
            12
        );
        var layout = GridWithColumns("192,*", left, body);
        layout.Background = CanvasBg;
        void Apply()
        {
            bool small = Preferences.CompactSidebar;
            version.Text = small ? stamp.Replace("-", "\n") : stamp;
            version.FontSize = small ? 9 : 12;
            layout.ColumnDefinitions[0].Width = new GridLength(small ? 58 : 192);
            left.Padding = new(small ? 7 : 12);
            logo.Width = logo.Height = small ? 35 : 62;
            selectors.IsVisible = word.IsVisible = !small;
            compactSelectors.IsVisible = small;
            buttons.Orientation = small ? Orientation.Vertical : Orientation.Horizontal;
            buttons.HorizontalAlignment = small ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            Glyph.Set(
                toggle,
                small ? "\uF054" : "\uF053",
                small ? UiText.Shell_ExpandSidebar : UiText.Shell_CollapseSidebar
            );
            foreach (var (id, b) in menu)
            {
                var glyph = Glyph.Symbol(navigationItems[id].Symbol, 15);
                b.HorizontalContentAlignment = small ? HorizontalAlignment.Center : HorizontalAlignment.Left;
                b.Content = small
                    ? glyph
                    : HorizontalStack(
                        glyph,
                        new TextBlock
                        {
                            Text = navigationItems[id].Caption,
                            FontSize = 14,
                            VerticalAlignment = VerticalAlignment.Center,
                        }
                    );
            }
        }
        toggle.Click += (_, _) =>
        {
            Preferences.CompactSidebar = !Preferences.CompactSidebar;
            Apply();
            Preferences.Save();
        };
        Apply();
        return layout;
    }
}
