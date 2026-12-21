using Godbert.Controls;
using Godbert.Desktop;
using Godbert.Explorer;
using Godbert.Studio.Animation;
using Godbert.Studio.Character;
using Godbert.Studio.Viewport;
using Godbert.Versions;
using Godbert.Workspace;

namespace Godbert.Studio;

sealed partial class StudioPage : PageBase
{
    CharacterPage? editor;
    CharacterPreset? Actor =>
        OwnerWindow.Preferences.Characters.GetValueOrDefault(OwnerWindow.Preferences.SelectedCharacter);
    readonly InlineDiff diff;
    readonly StudioLibrary library;
    readonly ListBox motions = new() { Height = 172 };
    readonly TextBox motionFilter = CreateTextBox(UiText.Studio_FindAnimation);
    readonly TextBlock motionCount = CreateLabel(UiText.Studio_Animations, 13, Accent);
    readonly ComboBox skills = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly TextBlock motionTitle = CreateLabel("");
    ILookup<(ushort Model, string Clip), MonsterAction>? matches;

    MonsterAction[] Links(PapFile.MonsterAnimation x) =>
        matches?[(x.ModelId, x.Clip.Name.ToLowerInvariant())].Where(a => a.MatchesFile(x)).ToArray() ?? [];

    PapFile.MonsterAnimation[] available = [];
    int request;
    readonly ComboBox resources = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly ContentControl player = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch,
    };
    readonly LoadingLayer loading = new(),
        indexingLayer = new();
    string modelPath = "";
    bool monsterPlayback;
    readonly Grid modelView,
        playView;
    readonly ModelViewport viewport;
    internal ModelViewport Viewport => viewport;
    readonly Button layerPicker = new() { MinWidth = 130, IsVisible = false };
    readonly Button pointKinds = new() { MinWidth = 105 };
    HashSet<string>? scenery,
        pointFilter;
    HashSet<string> people = [];

    Action? FestivalsChanged;
    readonly CheckBox collision = new() { Content = UiText.Common_Collision, IsVisible = false };
    readonly CheckBox markers = new() { Content = UiText.Studio_Points, IsVisible = false };
    Scene? levelScene;
    Subject? mapSubject;
    readonly CheckBox nearbyOnly = new() { Content = UiText.Studio_HighModelsNearbyOnly };
    readonly Button residents = new() { MinWidth = 125 };
    readonly TextBlock residentCount = CreateLabel();
    readonly Control terrainTools;
    readonly ComboBox category,
        part = CreateComboBox(
            new Named<string?>[]
            {
                new(UiText.Common_All, null),
                new(UiText.Studio_Head, "met"),
                new(UiText.Studio_Body, "top"),
                new(UiText.Studio_Hands, "glv"),
                new(UiText.Studio_Legs, "dwn"),
                new(UiText.Studio_Feet, "sho"),
            }
        );
    string? SelectedPart => (part.SelectedItem as Named<string?>)?.Value;
    readonly TextBox search = CreateTextBox(UiText.Studio_IDOrName),
        path = CreateTextBox(UiText.Studio_ModelPathHint);
    readonly ComboBox mountFilter = CreateComboBox(
        new[]
        {
            UiText.Studio_AllMonsters,
            UiText.Studio_MountsAllSeats,
            UiText.Studio_MountsWithRiderPose,
            UiText.Studio_MountsMissingPose,
            UiText.Studio_MountsMultiSeat,
            UiText.Studio_PetsMinions,
            UiText.Studio_OtherMonsters,
        }
    );
    readonly ComboBox expansion = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly Button tryOn = new() { Content = UiText.Studio_Try, IsEnabled = false };
    bool trying;
    readonly ListBox list = new();
    readonly SemaphoreSlim gate = new(1, 1);
    Subject[] entries = [];
    internal VersionKey Location =>
        new(
            VersionKind.Studio,
            StudioLibrary.Categories[category.SelectedIndex],
            list.SelectedItem is Subject entry ? VersionKey.StudioId(entry) : ""
        );

    internal override Task<VersionKey?> VersionItem() => Task.FromResult<VersionKey?>(Location);

    public StudioPage(Shell w, string? target, Asset? asset = null)
        : base(w)
    {
        diff = new InlineDiff(w, "studio", UiText.Studio_AllProjects, UiText.Studio_NewOnly);
        library = new(ClientSession, w.Preferences);
        viewport = new ModelViewport(w, true);
        modelView = new Grid { Children = { viewport.View } };
        ToolTip.SetTip(markers, UiText.Studio_LightsGoldEffectsPinkNPCsGreenEvent);
        nearbyOnly.IsChecked = OwnerWindow.Preferences.NearbyModelsOnly;
        ToolTip.SetTip(nearbyOnly, UiText.Studio_OffKeepsTheHighestAvailableModelLOD);
        ToolTip.SetTip(residents, UiText.Studio_ResidentLayersHint);
        void SelectLayers()
        {
            if (levelScene is not { } level)
                return;
            RunOperation(async () =>
            {
                using var progress = loading.BeginLoad();
                var ct = BeginOperation(UiText.Studio_SceneLayers);
                await gate.WaitAsync(ct);
                try
                {
                    var selected = scenery;
                    var kinds = pointFilter;
                    bool show = markers.IsChecked == true;
                    bool physics = collision.IsChecked == true;
                    var festival = selected == null ? selectedSeasons : null;
                    season.IsEnabled = selected == null;

                    var target = mapSubject;
                    bool full = nearbyOnly.IsChecked != true;
                    var result = await Task.Run(
                        () =>
                        {
                            var map =
                                level.FullGeometry != full && target != null
                                    ? target.Load(ClientSession, null, false, null, ct, full)
                                    : level;
                            var scene = map.SelectFestivals(
                                festival,
                                show,
                                ct,
                                collision: physics,
                                copy: false,
                                included: selected,
                                markerKinds: kinds
                            );
                            return (map, scene);
                        },
                        ct
                    );
                    var scene = result.scene;
                    await viewport.Show(scene, false, ct, keepView: true);
                    ct.ThrowIfCancellationRequested();
                    levelScene = result.map;
                    ApplyResidents();
                    OwnerWindow.SetStatus(scene.Summary);
                }
                finally
                {
                    gate.Release();
                }
            });
        }
        nearbyOnly.IsCheckedChanged += (_, _) =>
        {
            OwnerWindow.Preferences.NearbyModelsOnly = nearbyOnly.IsChecked == true;
            OwnerWindow.Preferences.Save();
            SelectLayers();
        };
        FestivalsChanged = SelectLayers;
        collision.IsCheckedChanged += (_, _) => SelectLayers();
        markers.IsCheckedChanged += (_, _) => SelectLayers();
        var actorTarget = target?.StartsWith("actor:") == true ? target.Split(':') : null;
        bool terrain = target?.StartsWith("territory:") == true;
        category = CreateComboBox(
            StudioLibrary.Categories.Select(StudioLibrary.DisplayName),
            Initial is { Kind: VersionKind.Studio } item
                    ? Math.Max(0, Array.IndexOf(StudioLibrary.Categories, item.Scope))
                : terrain ? StudioCategory.Territories
                : actorTarget?[1] == "2" ? StudioCategory.DemiHumans
                : target != null ? StudioCategory.Monsters
                : StudioCategory.Equipment
        );
        category.SelectionChanged += (_, _) => RunOperation(() => Browse(null));
        search.TextChanged += (_, _) => Filter();
        var monsterTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<Subject>(
            (entry, _) =>
            {
                var label = CreateLabel(entry?.Name ?? "");
                if (entry?.DisplayName is not { } names)
                    return label;
                var title = CreateLabel(names, 14, Accent);
                title.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
                title.MaxWidth = 220;
                var block = new StackPanel { Children = { title, CreateLabel(entry.Name, 12, Muted) } };
                ToolTip.SetTip(block, entry.ToString());
                return block;
            }
        );
        var itemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<Subject>(
            (entry, _) => GearRow(entry?.Id ?? 0, entry?.Name ?? "", entry?.Model is Xiv.Item)
        );
        expansion.SelectionChanged += (_, _) => Filter();
        void SearchHint()
        {
            expansion.IsVisible = category.SelectedIndex == StudioCategory.Territories;
            bool monsters = category.SelectedIndex == StudioCategory.Monsters;
            search.PlaceholderText =
                monsters ? UiText.Studio_IDModelOrName
                : category.SelectedIndex == StudioCategory.Equipment ? UiText.Studio_IDNameOrModel
                : UiText.Studio_IDOrName;
            list.ItemTemplate =
                monsters ? monsterTemplate
                : category.SelectedIndex == StudioCategory.Equipment ? itemTemplate
                : null;
        }
        SearchHint();
        category.SelectionChanged += (_, _) => SearchHint();
        category.HorizontalAlignment = HorizontalAlignment.Stretch;
        category.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        list.Tapped += (_, e) =>
        {
            if (
                e.Source is Control { DataContext: Subject subject }
                && subject == list.SelectedItem as Subject
            )
                RunOperation(() => Load(false));
        };
        list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                RunOperation(() => Load(false));
            }
        };

        mountFilter.HorizontalAlignment = HorizontalAlignment.Stretch;
        mountFilter.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var scan = Glyph.Button(
            "\uF002",
            UiText.Studio_ScanModelIDInGameFiles,
            () =>
                RunOperation(async () =>
                {
                    if (!int.TryParse(search.Text, out int model) || model is < 1 or > 9999)
                    {
                        Filter();
                        return;
                    }
                    bool demi = category.SelectedIndex == StudioCategory.DemiHumans;
                    var query = search.Text;
                    using var busy = indexingLayer.BeginLoad();
                    var ct = BeginOperation(UiText.Studio_LookingUpModelFolders);
                    int mode = demi ? 0 : mountFilter.SelectedIndex;
                    var hits = await Task.Run(
                        () =>
                            Subject
                                .Probe(ClientSession, demi, model, ct)
                                .Where(x => MatchesMount(ClientSession, x, mode, ct))
                                .ToArray(),
                        ct
                    );
                    if (ct.IsCancellationRequested || query != search.Text)
                        return;
                    list.ItemsSource = hits;
                    OwnerWindow.SetStatus(string.Format(UiText.Studio_MDLFilesFound, hits.Length));
                })
        );
        void SearchMode()
        {
            scan.IsVisible = category.SelectedIndex is StudioCategory.Monsters or StudioCategory.DemiHumans;
            scan.IsEnabled = int.TryParse(search.Text, out int id) && id is > 0 and <= 9999;
        }
        SearchMode();
        category.SelectionChanged += (_, _) => SearchMode();
        search.TextChanged += (_, _) => SearchMode();
        search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && scan.IsVisible && scan.IsEnabled)
            {
                scan.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                e.Handled = true;
            }
        };
        mountFilter.IsVisible = category.SelectedIndex == StudioCategory.Monsters;
        category.SelectionChanged += (_, _) =>
            mountFilter.IsVisible = category.SelectedIndex == StudioCategory.Monsters;
        mountFilter.SelectionChanged += (_, _) =>
        {
            if (category.SelectedIndex == StudioCategory.Monsters)
                RunOperation(() => Browse(null, true));
        };
        category.SelectionChanged += (_, _) =>
        {
            if (category.SelectedIndex < StudioCategory.Action && playView?.IsVisible == true)
                BackToModel(false);
        };
        motions.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<PapFile.MonsterAnimation>(
            (x, _) =>
            {
                if (x == null)
                    return CreateLabel("");
                var links = Links(x);
                var first = links.FirstOrDefault();
                string name = first?.Name is { Length: > 0 } text ? text : ClipTitle(x);
                var title = CreateLabel(
                    name
                        + (links.Length > 1 ? $"  +{links.Length - 1}" : "")
                        + (links.Any(a => a.Effects.Length > 0) ? UiText.Studio_FX : ""),
                    13
                );
                ToolTip.SetTip(
                    title,
                    x.ToString() + "\n" + string.Join("\n", links.Select(a => a.ToString()))
                );
                return title;
            }
        );
        var animationList = GridWithRows("Auto,Auto,Auto", motionCount, motionFilter, motions);
        animationList.IsVisible = false;
        list.SelectionChanged += (_, _) =>
        {
            int ticket = ++request;
            available = [];
            motions.ItemsSource = null;
            animationList.IsVisible = false;
            if ((monsterPlayback || skills.IsVisible) && playView?.IsVisible == true)
                BackToModel();
            if (
                category.SelectedIndex is not (StudioCategory.Monsters or StudioCategory.DemiHumans)
                || list.SelectedItem is not Subject { Model: Xiv.ModelChara monster }
            )
                return;
            animationList.IsVisible = true;
            motionCount.Text = UiText.Studio_IndexingAnimations;
            motionFilter.Text = "";
            RunOperation(async () =>
            {
                var actions = ClientSession.MonsterActions();
                var indexing = ClientSession.MonsterAnimations(monster.Type == 2);
                while (!indexing.IsCompleted)
                {
                    if (ticket != request || Lifetime.IsCancellationRequested)
                        return;
                    motionCount.Text = string.Format(
                        UiText.Studio_AnimationIndexProgress,
                        ClientSession.AnimationProgress
                    );
                    await Task.WhenAny(indexing, Task.Delay(200, Lifetime.Token));
                }
                var index = await indexing;
                if (ticket != request || Lifetime.IsCancellationRequested)
                    return;
                motionCount.Text = UiText.Studio_MatchingActions;
                try
                {
                    matches = await actions.WaitAsync(Lifetime.Token);
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                {
                    Settings.Log(ex.Message);
                }
                if (ticket != request || Lifetime.IsCancellationRequested)
                    return;
                available = index[monster.Model].ToArray();
                motionCount.Text = string.Format(
                    UiText.Studio_AnimationCount,
                    available.Length,
                    (monster.Type == 2 ? "d" : "m"),
                    monster.Model
                );
                FilterAnimations();
            });
        };
        motionFilter.TextChanged += (_, _) => FilterAnimations();
        motions.SelectionChanged += (_, _) =>
        {
            if (
                motions.SelectedItem is PapFile.MonsterAnimation action
                && list.SelectedItem is Subject { Model: Xiv.ModelChara monster }
            )
            {
                var links = Links(action);
                skills.SelectedIndex = -1;
                skills.ItemsSource = links;
                if (links.Length > 0)
                    skills.SelectedIndex = 0;
                else
                    RunOperation(() => PlayMonster(monster, action, null));
            }
        };
        skills.SelectionChanged += (_, _) =>
        {
            if (
                skills.SelectedItem is MonsterAction skill
                && motions.SelectedItem is PapFile.MonsterAnimation action
                && list.SelectedItem is Subject { Model: Xiv.ModelChara monster }
            )
                RunOperation(() => PlayMonster(monster, action, skill));
        };
        jobsScroll.Content = jobsPanel;
        ownerFilter.HorizontalAlignment = HorizontalAlignment.Stretch;
        void ShowOwner()
        {
            ownerFilter.IsVisible = category.SelectedIndex == StudioCategory.Action;
            jobsScroll.IsVisible = ownerFilter.IsVisible && ownerFilter.SelectedIndex == 1;
        }
        ShowOwner();
        category.SelectionChanged += (_, _) => ShowOwner();
        ownerFilter.SelectionChanged += (_, _) =>
        {
            ShowOwner();
            Filter();
        };
        var filters = new StackPanel
        {
            Spacing = 7,
            Children =
            {
                category,
                mountFilter,
                expansion,
                ownerFilter,
                jobsScroll,
                equipmentPanel,
                GridWithColumns("*,Auto", search, scan),
            },
        };
        var left = CreateCard(
            GridWithRows(
                "Auto,*,Auto",
                filters,
                new Grid { Children = { list, indexingLayer } },
                animationList
            ),
            8
        );
        resources.SelectionChanged += (_, _) =>
        {
            if (resources.SelectedItem is StudioClip clip)
                RunOperation(() => PlayClip(clip));
        };
        monsterPlayback = skills.IsVisible = false;
        motionTitle.Text = modelPath.Length == 0 ? UiText.Studio_GamePath : Path.GetFileName(modelPath);
        path.Text = modelPath;
        playView = new Grid { Children = { player }, IsVisible = false };
        path.PlaceholderText = UiText.Studio_GamePathMDLPAPAVFXTMB;
        path.IsVisible = false;
        var back = CreateButton(UiText.Studio_BackToModel, BackToModel);
        var selections = new Grid { Children = { resources, skills } };
        var jump = Glyph.Button(
            "\uF35D",
            UiText.Studio_OpenCasterModel,
            () =>
            {
                if (
                    list.SelectedItem is Subject { Sheet: "Action" } selected
                    && actionIndex?[selected.Id] is { ActorType: > 0 } info
                )
                    OwnerWindow.Navigate(PageId.Studio, $"actor:{info.ActorType}:{info.Model}");
            }
        );
        jump.IsVisible = false;
        list.SelectionChanged += (_, _) =>
        {
            var info = list.SelectedItem is Subject { Sheet: "Action" } chosen
                ? actionIndex?[chosen.Id]
                : null;
            jump.IsVisible = info?.ActorType > 0;
            if (jump.IsVisible)
                ToolTip.SetTip(
                    jump,
                    string.Format(
                        UiText.Studio_OpenActor,
                        (info!.ActorType == 2 ? UiText.Studio_DemiHumanPrefix : UiText.Studio_MonsterPrefix),
                        info.Model
                    )
                );
        };
        var metadata = CreateButton(
            UiText.Explorer_Meta,
            () => (player.Content as CutscenePanel)?.ToggleMetadata()
        );
        metadata.IsVisible = false;
        player.PropertyChanged += (_, change) =>
        {
            if (change.Property != ContentControl.ContentProperty)
                return;
            metadata.IsVisible = player.Content is CutscenePanel;
            back.IsVisible = selections.IsVisible = !metadata.IsVisible;
        };
        var playbackTools = GridWithColumns("Auto,*,Auto", metadata, selections, back);
        playbackTools.Bind(Control.IsVisibleProperty, playView.GetObservable(Control.IsVisibleProperty));
        void ShowTryOn()
        {
            tryOn.IsVisible = category.SelectedIndex == StudioCategory.Equipment;
            tryOn.IsEnabled = list.SelectedItem is Subject { Model: Xiv.Item or Xiv.EquipmentModel };
            tryOn.Content = trying ? UiText.Studio_Back : UiText.Studio_Try;
            part.IsVisible = category.SelectedIndex == StudioCategory.DemiHumans;
        }
        void UpdateTryOn()
        {
            ShowTryOn();
            if (tryOn.IsVisible && tryOn.IsEnabled)
                RunOperation(() => Load(false));
        }
        ToolTip.SetTip(tryOn, UiText.Studio_TryOnHint);
        tryOn.Click += (_, _) =>
        {
            trying = !trying;
            UpdateTryOn();
        };
        list.SelectionChanged += (_, _) => ShowTryOn();
        category.SelectionChanged += (_, _) =>
        {
            trying = false;
            ShowTryOn();
        };
        part.SelectionChanged += (_, _) =>
        {
            if (part.IsVisible && list.SelectedItem is Subject { Model: Xiv.ModelChara })
                RunOperation(() => Load(false));
        };
        ShowTryOn();
        var modelTools = HorizontalStack(tryOn, part);
        terrainTools = VerticalStack(
            CameraTools.Section(UiText.Viewport_Layers, VerticalStack(season, layerPicker)),
            CameraTools.Section(UiText.Viewport_Residents, VerticalStack(residents, residentCount)),
            CameraTools.Section(
                UiText.Viewport_Objects,
                VerticalStack(nearbyOnly, HorizontalStack(markers, collision), pointKinds)
            )
        );
        viewport.AddSettings(terrainTools);
        terrainTools.IsVisible = false;
        viewport.Toolbar.Bind(Control.IsVisibleProperty, modelView.GetObservable(Control.IsVisibleProperty));
        modelTools.Bind(Control.IsVisibleProperty, modelView.GetObservable(Control.IsVisibleProperty));
        string original = "";
        var address = CreateButton(
            UiText.Studio_GamePath,
            () =>
            {
                original = path.Text ?? "";
                path.IsVisible = true;
                path.Focus();
                path.SelectAll();
            }
        );
        address.Content = motionTitle;
        address.MaxWidth = 340;
        address.Background = Brushes.Transparent;
        ToolTip.SetTip(address, UiText.Studio_EditGamePath);
        var heading = GridWithColumns(
            "Auto,*,Auto,Auto",
            address,
            new Grid { Children = { modelTools, playbackTools } },
            jump,
            viewport.Toolbar
        );
        void Finish(bool commit)
        {
            if (!path.IsVisible)
                return;
            var value = path.Text?.Trim();
            path.IsVisible = false;
            if (commit && !string.IsNullOrEmpty(value) && value != original)
                RunOperation(() => Load(false, true));
            else
                path.Text = original;
        }
        path.KeyDown += (_, e) =>
        {
            if (e.Key is Avalonia.Input.Key.Enter or Avalonia.Input.Key.Escape)
            {
                e.Handled = true;
                Finish(e.Key == Avalonia.Input.Key.Enter);
            }
        };
        path.LostFocus += (_, _) => Finish(true);
        // Clicking the GPU surface does not move keyboard focus on every platform.
        void OpenOnOutsidePress(object? sender, Avalonia.Input.PointerPressedEventArgs e)
        {
            if (path.IsVisible && !path.IsPointerOver)
                Finish(true);
        }
        diff.Changed += () => RunOperation(() => Browse(null, true));
        var divider = new GridSplitter
        {
            ResizeDirection = GridResizeDirection.Columns,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = PanelBg,
        };
        var browser = GridWithColumns(
            "273,6,*",
            left,
            divider,
            GridWithRows(
                "Auto,*",
                new Grid { Children = { heading, path } },
                new Grid { Children = { modelView, playView, loading } }
            )
        );
        browser.ColumnSpacing = 2;
        var columns = browser.ColumnDefinitions;
        columns[0].MinWidth = 210;
        columns[2].MinWidth = 620;
        void ResizeSidebar()
        {
            columns[0].MaxWidth = Math.Max(210, browser.Bounds.Width - 630);
            columns[0].Width = new GridLength(
                Math.Clamp(OwnerWindow.Preferences.StudioSidebarWidth, 210, columns[0].MaxWidth)
            );
        }
        browser.SizeChanged += (_, _) => ResizeSidebar();
        divider.DragCompleted += (_, _) =>
        {
            OwnerWindow.Preferences.StudioSidebarWidth = columns[0].Width.Value;
            OwnerWindow.Preferences.Save();
        };
        browser.AddHandler(
            Control.PointerPressedEvent,
            OpenOnOutsidePress,
            Avalonia.Interactivity.RoutingStrategies.Tunnel
        );
        var host = new ContentControl
        {
            IsVisible = false,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        var actors = new ComboBox { Width = 215 };
        bool filling = false,
            reloadEditor = false;
        void Fill(string key)
        {
            filling = true;
            var choices = OwnerWindow
                .Preferences.Characters.Keys.Order()
                .Select(k => new Named<string>(k, k))
                .Prepend(new(UiText.Studio_DefaultActor, ""))
                .ToArray();
            actors.ItemsSource = choices;
            actors.SelectedItem = choices.FirstOrDefault(a => a.Value == key) ?? choices[0];
            filling = false;
        }
        Fill(OwnerWindow.Preferences.SelectedCharacter);
        actors.SelectionChanged += (_, _) =>
        {
            if (filling || actors.SelectedItem is not Named<string> choice)
                return;
            OwnerWindow.Preferences.SelectedCharacter = choice.Value;
            OwnerWindow.Preferences.Save();
            if (host.IsVisible)
                editor?.LoadPreset(choice.Value);
            else
                reloadEditor = true;
            if (tryOn.IsVisible && trying && !host.IsVisible)
                UpdateTryOn();
            if (playView.IsVisible && player.Content is CutscenePanel cut)
            {
                var next = cut.ChangePlayer(
                    ClientSession,
                    BeginOperation(UiText.Studio_UpdatingPlayerCharacter),
                    Actor?.Copy()
                );
                cut.Dispose();
                player.Content = next;
            }
            else if (playView.IsVisible && resources.SelectedItem is StudioClip clip && clip.IsMotion)
            {
                if (list.SelectedItem is Subject { Sheet: "WeaponTimeline" } weapon)
                    RunOperation(() => ShowResources(weapon));
                else
                    RunOperation(() => PlayClip(clip));
            }
        };
        var toggle = Glyph.Button("\uF007", UiText.Studio_Character, () => { });
        var fresh = CreateButton(UiText.Common_New, () => editor?.LoadPreset(""));
        fresh.IsVisible = false;
        toggle.Click += (_, _) =>
        {
            fresh.IsVisible = host.IsVisible = !host.IsVisible;
            browser.IsVisible = !host.IsVisible;
            Glyph.Set(
                toggle,
                host.IsVisible ? "\uF1B2" : "\uF007",
                host.IsVisible ? UiText.Studio_BackToStudio : UiText.Studio_Character
            );
            if (!host.IsVisible)
            {
                if (tryOn.IsVisible && trying)
                    UpdateTryOn();
                return;
            }
            if (playView.IsVisible)
                BackToModel();
            if (editor != null)
            {
                if (reloadEditor)
                    editor.LoadPreset(OwnerWindow.Preferences.SelectedCharacter);
                reloadEditor = false;
                return;
            }
            reloadEditor = false;
            editor = new CharacterPage(OwnerWindow, Fill);
            host.Content = editor.View;
            RunOperation(editor.Initialize);
        };
        w.PageTools.Content = HorizontalStack(toggle, actors, fresh);
        View = new Grid { Children = { browser, host } };
        if (actorTarget != null)
            RunOperation(() => Browse(null, actorModel: int.Parse(actorTarget[2])));
        else if (target != null && !terrain)
        {
            path.Text = target;
            RunOperation(() => Load(false, true, asset));
        }
        else
            RunOperation(() => Browse(terrain ? int.Parse(target![10..]) : null));
    }

    public override void Cancel()
    {
        editor?.Cancel();
        base.Cancel();
        viewport.Cancel();
    }

    public override void Dispose()
    {
        StopPlayback();
        editor?.Dispose();
        base.Dispose();
        viewport.Dispose();
        foreach (var icon in categoryImages.Values)
            icon.Dispose();
    }
}
