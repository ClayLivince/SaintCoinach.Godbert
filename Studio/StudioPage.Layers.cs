using Godbert.Workspace;

namespace Godbert.Studio;

sealed partial class StudioPage
{
    void ApplyResidents()
    {
        if (levelScene == null)
            return;
        viewport.SelectResidents(
            levelScene
                .ResidentLayers.Where(group => people.Contains(group.Key))
                .SelectMany(group => group)
                .ToArray(),
            (loaded, markers) =>
                residentCount.Text =
                    loaded + markers == 0 ? "" : string.Format(UiText.Studio_LoadedSkipped, loaded, markers)
        );
    }

    void LayerMenu(
        Button button,
        string title,
        (string Key, string Label)[] items,
        bool allByDefault,
        Action<HashSet<string>?> apply
    )
    {
        var menu = new Avalonia.Controls.Flyout();
        var filter = CreateTextBox(UiText.Studio_FilterLayers);
        var list = new StackPanel();
        var checks = items.Select(item => (item.Key, Box: new CheckBox { Content = item.Label })).ToArray();
        foreach (var c in checks)
            list.Children.Add(c.Box);
        HashSet<string>? saved = allByDefault ? null : [];
        void Caption() =>
            button.Content =
                title
                + (
                    saved == null
                        ? (button == layerPicker ? UiText.Studio_Composite : UiText.Studio_All)
                        : $" ({saved.Count})"
                );
        Caption();
        void Save(HashSet<string>? selected)
        {
            saved = selected;
            Caption();
            menu.Hide();
            apply(saved);
            if (button == residents)
                ApplyResidents();
            else if (button == pointKinds && markers.IsChecked != true && selected?.Count != 0)
                markers.IsChecked = true;
            else
                FestivalsChanged?.Invoke();
        }
        var commit = CreateButton(
            UiText.Common_Apply,
            () => Save(checks.Where(c => c.Box.IsChecked == true).Select(c => c.Key).ToHashSet()),
            true
        );
        void Refresh() =>
            commit.IsEnabled = button != layerPicker || checks.Any(c => c.Box.IsChecked == true);
        foreach (var c in checks)
            c.Box.IsCheckedChanged += (_, _) => Refresh();
        menu.Opened += (_, _) =>
        {
            filter.Text = "";
            foreach (var c in checks)
                c.Box.IsChecked = saved?.Contains(c.Key) ?? (button == pointKinds);
            Refresh();
        };
        filter.TextChanged += (_, _) =>
        {
            foreach (var c in checks)
                c.Box.IsVisible = c
                    .Box.Content!.ToString()!
                    .Contains(filter.Text ?? "", StringComparison.OrdinalIgnoreCase);
        };
        var tools = HorizontalStack(
            CreateButton(
                UiText.Common_Clear,
                () =>
                {
                    foreach (var c in checks)
                        c.Box.IsChecked = false;
                }
            ),
            commit
        );
        if (allByDefault)
            tools.Children.Insert(
                0,
                CreateButton(
                    button == layerPicker ? UiText.Studio_CompositeMode : UiText.Studio_AllKinds,
                    () => Save(null)
                )
            );
        menu.Content = GridWithRows(
            "Auto,*,Auto",
            filter,
            new ScrollViewer
            {
                Content = list,
                MaxHeight = 370,
                MinWidth = 350,
                MaxWidth = 560,
            },
            tools
        );
        button.Flyout = menu;
    }

    readonly Button season = new()
    {
        MinWidth = 126,
        MaxWidth = 190,
        IsVisible = false,
    };
    Festival[]? selectedSeasons = [];

    void FestivalMenu(Scene level)
    {
        selectedSeasons = [];
        season.Content = UiText.Studio_BaseLayers;
        var menu = new Avalonia.Controls.Flyout();
        var items = new StackPanel();
        var choices = new List<(Festival Key, CheckBox Box)>();
        TypedSheet<Xiv.Festival>? names = null;
        try
        {
            names = ClientSession.GameData.TryGetSheet<Xiv.Festival>();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Settings.Log(ex.Message);
        }
        foreach (var key in level.Festivals)
        {
            string name = "";
            try
            {
                name = names?.GetOrDefault(key.Id)?.Name.ToString() ?? "";
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Settings.Log(ex.Message);
            }
            var box = new CheckBox
            {
                Content = string.IsNullOrWhiteSpace(name) ? key.ToString() : $"{key}   {name}",
            };
            choices.Add((key, box));
            items.Children.Add(box);
        }
        void Apply(Festival[]? festivals)
        {
            selectedSeasons = festivals;
            season.Content = festivals switch
            {
                null => UiText.Studio_AllLayers,
                { Length: 0 } => UiText.Studio_BaseLayers,
                { Length: 1 } => festivals[0].ToString(),
                _ => string.Format(UiText.Studio_Festivals, festivals.Length),
            };
            menu.Hide();
            FestivalsChanged?.Invoke();
        }
        menu.Opened += (_, _) =>
        {
            foreach (var (key, box) in choices)
                box.IsChecked = selectedSeasons?.Contains(key) ?? true;
        };
        menu.Content = GridWithRows(
            "*,Auto",
            new ScrollViewer
            {
                Content = items,
                MaxHeight = 370,
                MinWidth = 300,
            },
            HorizontalStack(
                CreateButton(UiText.Studio_Base, () => Apply([])),
                CreateButton(UiText.Studio_AllLayers, () => Apply(null)),
                CreateButton(
                    UiText.Common_Apply,
                    () => Apply(choices.Where(c => c.Box.IsChecked == true).Select(c => c.Key).ToArray()),
                    true
                )
            )
        );
        season.Flyout = menu;
    }
}
