using Godbert.Controls;
using Godbert.Desktop;
using Godbert.Studio.Viewport;
using Godbert.Workspace;
using Slot = SaintCoinach.Xiv.EquipmentSlot;

namespace Godbert.Studio.Character;

sealed partial class CharacterPage : PageBase
{
    readonly CharacterBuilder maker;
    readonly ModelViewport viewport;
    readonly LoadingLayer loading = new();
    readonly Action<string> saved;
    readonly TextBox name = CreateTextBox(UiText.Character_PresetName),
        gearQuery = CreateTextBox(UiText.Character_ItemNameOrID),
        npcQuery = CreateTextBox(UiText.Character_ENPCNameOrID);
    readonly ComboBox npcRace = Picker(),
        npcTribe = Picker(),
        npcGender = Picker(),
        npcGear = Picker();
    readonly CheckBox visor = new() { Content = UiText.Character_RaiseVisor };
    bool updatingDyes;
    readonly ComboBox gearCategory = Picker();
    Garment[]? categorySource;
    readonly ComboBox skin = Picker(),
        origin = Picker(),
        face = Picker(),
        hair = Picker(),
        tail = Picker();
    readonly TextBlock notice = CreateLabel("", 13, Muted),
        source = CreateLabel("", 13, Muted);
    readonly ListBox gearList = new(),
        npcList = new();
    readonly TextBox details = CreateOutputBox();
    readonly TabControl tabs = new();
    readonly Button save;
    CharacterPreset current = new();
    CharacterOrigin[] origins = [];
    ILookup<Slot, Garment>? gear;
    readonly Dictionary<(int Body, Slot Slot), Garment[]> available = [];

    CharacterPreset ReadNpc(NpcChoice entry) => maker.Import(entry, gear);

    NpcChoice[] npcs = [];
    bool syncing,
        ready,
        paused;
    int poseId;
    WeaponDisplay weaponMode;
    CharacterPreset? previewNpc;
    readonly Dictionary<int, Bitmap?> thumbnails = [];
    Dictionary<(int Code, int Value), int> icons = [];

    Control Option(int code, int value)
    {
        int id = icons.GetValueOrDefault((code, value));
        if (id == 0 && code == 5 && value is > 100 and < 200)
            id = icons.GetValueOrDefault((code, value - 100));
        var bitmap = LoadThumbnail(id);
        var number = CreateLabel((code == 12 ? value + 1 : value).ToString(), 13);
        if (bitmap == null)
            return code == 12 ? new Border() : number;
        var image = new Image
        {
            Source = bitmap,
            Width = code == 12 ? 30 : 42,
            Height = code == 12 ? 30 : 42,
            Stretch = Stretch.Uniform,
        };
        ToolTip.SetTip(image, string.Format(UiText.Common_IconNumber, id));
        return code == 12 ? image : HorizontalStack(image, number);
    }

    Bitmap? LoadThumbnail(int id)
    {
        if (id > 0 && !thumbnails.ContainsKey(id))
        {
            try
            {
                thumbnails[id] = Pictures
                    .LoadIcon(ClientSession, id, true, false, 64, Lifetime.Token)
                    .Bitmap();
            }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
            {
                thumbnails[id] = null;
            }
        }
        return thumbnails.GetValueOrDefault(id);
    }

    void Illustrate(ComboBox box, int code)
    {
        box.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<int>((id, _) => Option(code, id));
    }

    Control PoseBar()
    {
        var bar = new WrapPanel { ItemSpacing = 5, LineSpacing = 4 };
        int[] ids = [0, 91, 92, 93, 107, 108, -1];
        var poses = CreateComboBox(
            ids.Select(id =>
                    id switch
                    {
                        0 => UiText.Common_Idle,
                        -1 => UiText.Character_TPose,
                        _ => string.Format(UiText.Character_Emote, id),
                    }
                )
                .ToArray()
        );
        poses.Name = "PosePicker";
        poses.SelectionChanged += (_, _) =>
        {
            if (poses.SelectedIndex < 0)
                return;
            poseId = ids[poses.SelectedIndex];
            Refresh(previewNpc);
        };
        bar.Children.Add(HorizontalStack(CreateLabel(UiText.Character_Pose, 13, Muted), poses));
        var pause = Glyph.Button("\uF04C", UiText.Common_Pause, () => { });
        PlaybackShortcut.Register(pause);
        pause.Click += (_, _) =>
        {
            paused = !paused;
            viewport.Pause(paused);
            Glyph.Set(pause, paused ? "\uF04B" : "\uF04C", paused ? UiText.Common_Play : UiText.Common_Pause);
        };
        bar.Children.Add(pause);
        var weapons = CreateComboBox(Enum.GetValues<WeaponDisplay>());
        ToolTip.SetTip(weapons, UiText.Character_Weapons);
        weapons.SelectionChanged += (_, _) =>
        {
            if (weapons.SelectedItem is WeaponDisplay mode)
            {
                var previous = weaponMode;
                weaponMode = mode;
                Refresh(previewNpc, previous);
            }
        };
        bar.Children.Add(HorizontalStack(CreateLabel(UiText.Character_Weapons, 12, Muted), weapons));
        return bar;
    }

    string loaded = "";

    static ComboBox Picker() => new() { HorizontalAlignment = HorizontalAlignment.Stretch };

    static Control Field(string label, Control control) =>
        GridWithColumns("116,*", CreateLabel(label, 13, Muted), control);

    public CharacterPage(Shell w, Action<string> onSave)
        : base(w)
    {
        maker = new(ClientSession.GameData);
        saved = onSave;
        viewport = new ModelViewport(w, true);
        notice.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        origin.PlaceholderText = UiText.Character_CharaMake;
        name.MaxLength = 96;
        ToolTip.SetTip(gearList, UiText.Character_AvailableEquipmentHint);
        ToolTip.SetTip(source, UiText.Character_ImportedParametersHelp);
        skin.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<SkinTone>(
            (tone, _) =>
                HorizontalStack(
                    new Border
                    {
                        Width = 36,
                        Height = 18,
                        CornerRadius = new CornerRadius(3),
                        Background = new SolidColorBrush(Color.FromRgb(tone.R, tone.G, tone.B)),
                    },
                    CreateLabel(tone.Index.ToString())
                )
        );
        skin.SelectionChanged += (_, _) =>
        {
            if (syncing || skin.SelectedItem is not SkinTone tone)
                return;
            current.Parameters[CharacterParameter.SkinColor] = tone.Index;
            Refresh();
        };
        var appearance = VerticalStack(
            Field(UiText.Character_Race, origin),
            Field(UiText.Character_Face, face),
            Field(UiText.Character_Skin, skin),
            Field(UiText.Character_Hair, hair),
            Field(UiText.Character_TailOrEars, tail),
            source,
            controls
        );
        gearList.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<Garment>(
            (item, _) => GearRow(item?.Id ?? 0, item?.ToString() ?? "")
        );
        gearCategory.SelectionChanged += (_, _) => FilterGear();
        var equipment = GridWithRows(
            "Auto,Auto,Auto,*",
            VerticalStack(CreateEquipmentGrid(), CreateDyeControls(), visor),
            gearCategory,
            gearQuery,
            gearList
        );
        visor.IsCheckedChanged += (_, _) =>
        {
            if (syncing || updatingDyes)
                return;
            current.Parameters[CharacterParameter.Visor] = visor.IsChecked == true ? 1 : 0;
            Refresh();
        };
        ToolTip.SetTip(details, UiText.Character_ModelMatchHint);
        npcGear.ItemsSource = new[]
        {
            UiText.Character_AnyGear,
            UiText.Character_Equipped,
            UiText.Character_Unequipped,
            UiText.Character_Unavailable,
            UiText.Character_Missing,
        };
        ToolTip.SetTip(npcGear, UiText.Character_GearFilterHelp);
        npcGender.ItemsSource = new[]
        {
            UiText.Character_AllGenders,
            UiText.Character_Male,
            UiText.Character_Female,
        };
        npcGender.SelectedIndex = 0;
        npcGear.SelectedIndex = 0;
        var npc = GridWithRows(
            "Auto,Auto,Auto,*,Auto,*,Auto",
            npcQuery,
            GridWithColumns("*,*", npcRace, npcTribe),
            GridWithColumns("*,*", npcGender, npcGear),
            npcList,
            CreateLabel(UiText.Character_SourceParameters, 13, Muted),
            details,
            CreateButton(UiText.Character_CopyToCharacter, Import, true)
        );
        tabs.ItemsSource = new TabItem[]
        {
            new()
            {
                Header = UiText.Character_Look,
                Content = new ScrollViewer { Content = appearance, Padding = new(0, 0, 14, 0) },
            },
            new() { Header = UiText.Character_Gear, Content = equipment },
            new() { Header = UiText.Character_ENPC, Content = npc },
        };
        save = CreateButton(UiText.Character_SaveUse, Save, true);
        View = GridWithColumns(
            "366,*",
            CreateCard(GridWithRows("Auto,*,Auto", GridWithColumns("*,Auto", name, save), tabs, notice)),
            GridWithRows(
                "Auto,*",
                GridWithColumns("*,Auto", PoseBar(), viewport.Toolbar),
                new Grid { Children = { viewport.View, loading } }
            )
        );
        name.TextChanged += (_, _) => UpdateSave();
        gearQuery.TextChanged += (_, _) => FilterGear();
        gearList.SelectionChanged += (_, _) =>
        {
            if (gearList.SelectedItem is Garment item)
                Equip(item);
        };
        npcRace.SelectionChanged += (_, _) => UpdateTribes();
        npcTribe.SelectionChanged += (_, _) => FilterNpc();
        npcGender.SelectionChanged += (_, _) => FilterNpc();
        npcGear.SelectionChanged += (_, _) => FilterNpc();
        npcQuery.TextChanged += (_, _) => FilterNpc();
        tabs.SelectionChanged += (_, e) =>
        {
            if (e.Source != tabs)
                return;
            UpdateSave();
            if (tabs.SelectedIndex == 2)
                PreviewNpc();
            else
                Refresh();
        };
        npcList.SelectionChanged += (_, _) => PreviewNpc();
        void PreviewNpc()
        {
            if (tabs.SelectedIndex != 2)
                return;
            details.Text = "";
            if (npcList.SelectedItem is not NpcChoice row)
            {
                Refresh();
                return;
            }
            try
            {
                var c = ReadNpc(row);
                details.Text =
                    string.Format(UiText.Character_ModelAvailability, row.Gear, row.Loaded, row.Requested)
                    + string.Join(
                        "\n",
                        c.Parameters.Select(p => $"{p.Key}   {p.Value}")
                            .Concat(c.Equipment.Select(e => $"{e.Key}   {e.Value}  [{e.Value.Model}]"))
                    );
                Refresh(c);
            }
            catch (Exception e)
            {
                details.Text = ErrorMessage(e);
                Refresh();
            }
        }
        origin.SelectionChanged += (_, _) =>
        {
            if (syncing || origin.SelectedItem is not CharacterOrigin entry)
                return;
            current.Parameters.Remove(CharacterParameter.BodyType);
            current = current with
            {
                Race = entry.Race,
                Tribe = entry.Tribe,
                Gender = entry.Gender,
                Face = 1,
                Hair = 1,
                Tail = 1,
            };
            Sync(false);
        };
        foreach (var box in new[] { face, hair, tail })
            box.SelectionChanged += (_, _) =>
            {
                if (syncing)
                    return;
                bool changedFace = box == face;
                current = current with
                {
                    Face = face.SelectedItem as int? ?? 0,
                    Hair = hair.SelectedItem as int? ?? 0,
                    Tail = tail.SelectedItem as int? ?? 0,
                };
                if (changedFace)
                {
                    icons = maker.ChoiceIcons(current);
                    BuildOptions();
                }
                Refresh();
            };
    }

    public async Task Initialize()
    {
        if (ready)
            return;
        ready = true;
        var ct = Lifetime.Token;
        notice.Text = UiText.Character_ReadingCharaMake;
        try
        {
            origins = await Task.Run(maker.Origins, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            Settings.Log(e.Message);
        }
        ct.ThrowIfCancellationRequested();
        origin.ItemsSource = origins;
        npcRace.ItemsSource = new[] { new Named<int>(UiText.Character_AllRaces, 0) }
            .Concat(
                Enumerable
                    .Range(1, 8)
                    .Select(i => new Named<int>(
                        origins.FirstOrDefault(o => o.Race == i)?.Name.Split(" · ")[0]
                            ?? string.Format(UiText.Character_RaceNumber, i),
                        i
                    ))
            )
            .ToArray();
        npcRace.SelectedIndex = 0;
        LoadPreset(OwnerWindow.Preferences.SelectedCharacter);
        gearQuery.PlaceholderText = UiText.Character_LoadingItems;
        npcQuery.PlaceholderText = UiText.Character_LoadingResidents;
        palette = await Task.Run(() => ReadDyePalette(ct), ct);
        ct.ThrowIfCancellationRequested();
        RefreshEquipmentGrid();
        FilterGear();
        try
        {
            gear = await Task.Run(() => maker.Wardrobe(ct), ct);
            ct.ThrowIfCancellationRequested();
            FilterGear();
            gearQuery.PlaceholderText = UiText.Character_ItemNameOrID;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            gearQuery.PlaceholderText = UiText.Character_ItemsUnavailable;
            ToolTip.SetTip(gearQuery, ErrorMessage(e));
        }
        try
        {
            npcs = await Task.Run(() => maker.Residents(ct), ct);
            ct.ThrowIfCancellationRequested();
            UpdateTribes();
            npcQuery.PlaceholderText = UiText.Character_ENPCNameOrID;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            npcQuery.PlaceholderText = UiText.Character_ENPCUnavailable;
            ToolTip.SetTip(npcQuery, ErrorMessage(e));
        }
    }

    void UpdateTribes()
    {
        int race = npcRace.SelectedItem is Named<int> r ? r.Value : 0;
        int previous = npcTribe.SelectedItem is Named<int> t ? t.Value : 0;
        var tribes = origins
            .Where(o => race == 0 || o.Race == race)
            .DistinctBy(o => o.Tribe)
            .OrderBy(o => o.Tribe)
            .Select(o => new Named<int>(
                o.Name.Split(" · ").ElementAtOrDefault(1) ?? string.Format(UiText.Character_Tribe, o.Tribe),
                o.Tribe
            ))
            .ToList();
        foreach (
            var id in npcs.Where(n => race == 0 || n.Race == race).Select(n => n.Tribe).Distinct().Order()
        )
            if (id > 0 && tribes.All(t => t.Value != id))
                tribes.Add(new(string.Format(UiText.Character_Tribe, id), id));
        tribes.Insert(0, new(UiText.Character_AllTribes, 0));
        npcTribe.ItemsSource = tribes;
        npcTribe.SelectedIndex = Math.Max(0, tribes.FindIndex(t => t.Value == previous));
        FilterNpc();
    }

    void FilterNpc()
    {
        string q = npcQuery.Text?.Trim() ?? "";
        int race = npcRace.SelectedItem is Named<int> r ? r.Value : 0;
        int tribe = npcTribe.SelectedItem is Named<int> t ? t.Value : 0;
        int gender = npcGender.SelectedIndex - 1;
        int state = npcGear.SelectedIndex;
        npcList.ItemsSource = npcs.Where(n =>
                (race == 0 || n.Race == race)
                && (tribe == 0 || n.Tribe == tribe)
                && (gender < 0 || n.Gender == gender)
                && (state <= 0 || (int)n.Gear == state)
                && (q == "" || n.ToString().Contains(q, StringComparison.OrdinalIgnoreCase))
            )
            .ToArray();
    }

    void Import()
    {
        if (npcList.SelectedItem is not NpcChoice entry)
            return;
        try
        {
            var c = ReadNpc(entry);
            if (c.Race is < 1 or > 8 || c.Gender > 1)
            {
                notice.Text = UiText.Character_ThisNPCHasNoHumanAppearance;
                return;
            }
            current = c;
            loaded = "";
            name.Text = entry.Name == "" ? string.Format(UiText.Character_NpcNumber, entry.Id) : entry.Name;
            tabs.SelectedIndex = 0;
            Sync(true);
        }
        catch (Exception e)
        {
            notice.Text = ErrorMessage(e);
        }
    }

    void UpdateSave()
    {
        string key = name.Text?.Trim() ?? "";
        save.IsEnabled =
            tabs.SelectedIndex != 2
            && key.Length > 0
            && (!OwnerWindow.Preferences.Characters.ContainsKey(key) || key == loaded);
        save.Content = key != "" && key == loaded ? UiText.Character_UpdateUse : UiText.Character_SaveUse;
        ToolTip.SetTip(
            save,
            save.IsEnabled
                ? UiText.Character_UseThisCharacterForHumanActions
                : UiText.Character_EnterAnUnusedPresetName
        );
    }

    void Save()
    {
        string key = name.Text?.Trim() ?? "";
        if (key == "" || !save.IsEnabled)
            return;
        var previous = OwnerWindow.Preferences.Characters.GetValueOrDefault(key);
        var selected = OwnerWindow.Preferences.SelectedCharacter;
        OwnerWindow.Preferences.Characters[key] = current.Copy();
        OwnerWindow.Preferences.SelectedCharacter = key;
        if (!OwnerWindow.Preferences.TrySave())
        {
            OwnerWindow.Preferences.SelectedCharacter = selected;
            if (previous == null)
                OwnerWindow.Preferences.Characters.Remove(key);
            else
                OwnerWindow.Preferences.Characters[key] = previous;
            notice.Text = UiText.Character_SavePresetFailed;
            return;
        }
        loaded = key;
        saved(key);
        UpdateSave();
        notice.Text = string.Format(UiText.Character_Saved, key);
    }

    public void LoadPreset(string key)
    {
        if (tabs.SelectedIndex == 2)
            tabs.SelectedIndex = 0;
        loaded = key;
        current = OwnerWindow.Preferences.Characters.GetValueOrDefault(key)?.Copy() ?? new();
        name.Text = key;
        Sync(true);
    }

    readonly StackPanel controls = VerticalStack();

    void BuildOptions()
    {
        controls.Children.Clear();
        var options = maker.Options(current);
        int GetParameter(string k, int fallback = 0) => current.Parameters.GetValueOrDefault(k, fallback);
        void SetParameter(string k, int value)
        {
            if (syncing)
                return;
            current.Parameters[k] = value;
            Refresh();
        }
        void Add(string label, Control node) =>
            controls.Children.Add(GridWithColumns("116,*", CreateLabel(label, 13, Muted), node));
        void AddSection(string title) => controls.Children.Add(CreateLabel(title, 14, Accent));
        void AddFlag(string label, string key, int bit = 128)
        {
            var box = new CheckBox { Name = key, IsChecked = (GetParameter(key) & bit) != 0 };
            Avalonia.Automation.AutomationProperties.SetName(box, label);
            box.IsCheckedChanged += (_, _) =>
                SetParameter(key, box.IsChecked == true ? GetParameter(key) | bit : GetParameter(key) & ~bit);
            Add(label, box);
        }
        void AddColorPicker(string label, string key, int fallback, bool dual = false)
        {
            var box = Picker();
            box.Name = key;
            box.ItemTemplate = skin.ItemTemplate;
            int value = GetParameter(key, fallback);
            var tones = maker
                .Palette(current, key)
                .Where(t => t.Index == value || (dual ? t.Index % 128 < 96 : t.Index < 192))
                .ToArray();
            box.ItemsSource = tones;
            box.SelectedIndex = Array.FindIndex(tones, t => t.Index == value);
            box.SelectionChanged += (_, _) =>
            {
                if (box.SelectedItem is SkinTone t)
                    SetParameter(key, t.Index);
            };
            Add(label, box);
        }
        void Range(string label, string key, int code)
        {
            if (!options.ContainsKey(code))
                return;
            int initial = Math.Clamp(GetParameter(key, 50), 0, 100);
            var slider = new Slider
            {
                Name = key,
                Minimum = 0,
                Maximum = 100,
                TickFrequency = 1,
                IsSnapToTickEnabled = true,
                Value = initial,
            };
            var number = CreateLabel(initial.ToString(), 12, Muted);
            slider.ValueChanged += (_, _) =>
            {
                int v = (int)slider.Value;
                number.Text = v.ToString();
                SetParameter(key, v);
            };
            Add(label, GridWithColumns("*,32", slider, number));
        }
        void ChoiceField(string label, string key, int code, int fallback, int[]? explicitIds = null)
        {
            if (!options.TryGetValue(code, out int count))
                return;
            var box = Picker();
            int value = GetParameter(key, fallback) & 127;
            int[] choices = explicitIds ?? Enumerable.Range(0, Math.Min(128, count)).ToArray();
            if (!choices.Contains(value))
                choices = [value, .. choices];
            Illustrate(box, code);
            box.ItemsSource = choices;
            box.SelectedItem = value;
            box.SelectionChanged += (_, _) =>
            {
                if (box.SelectedItem is int id)
                    SetParameter(key, (GetParameter(key) & 128) | id);
            };
            Add(label, box);
        }
        AddSection(UiText.Character_Body);
        Range(UiText.Character_Height, CharacterParameter.Height, 3);
        Range(
            current.Race switch
            {
                8 => UiText.Character_EarLength,
                4 or 6 or 7 => UiText.Character_TailLength,
                _ => UiText.Character_MuscleTone,
            },
            CharacterParameter.BustOrTone1,
            21
        );
        Range(UiText.Character_Bust, CharacterParameter.ExtraFeature2OrBust, 23);
        AddSection(UiText.Character_HairAndEyes);
        AddColorPicker(UiText.Character_HairColor, CharacterParameter.HairColor, 5);
        AddFlag(UiText.Character_Highlights, CharacterParameter.HairHighlight);
        AddColorPicker(UiText.Character_HighlightColor, CharacterParameter.HairHighlightColor, 1);
        AddColorPicker(UiText.Character_LeftEye, CharacterParameter.EyeColor, 37);
        AddColorPicker(
            UiText.Character_RightEye,
            CharacterParameter.EyeHeterochromia,
            GetParameter(CharacterParameter.EyeColor, 37)
        );
        AddFlag(UiText.Character_SmallIrises, CharacterParameter.EyeShape);
        AddSection(UiText.Character_Face);
        ChoiceField(UiText.Character_Jaw, CharacterParameter.Jaw, 18, 1);
        ChoiceField(UiText.Character_EyeShape, CharacterParameter.EyeShape, 16, 2);
        ChoiceField(UiText.Character_Eyebrows, CharacterParameter.Eyebrows, 14, 2);
        ChoiceField(UiText.Character_Nose, CharacterParameter.Nose, 17, 2);
        ChoiceField(UiText.Character_Mouth, CharacterParameter.Mouth, 19, 1);
        AddFlag(UiText.Character_LipColor, CharacterParameter.Mouth);
        AddColorPicker(UiText.Character_Lips, CharacterParameter.LipColor, 20, true);
        AddSection(UiText.Character_FacialFeatures);
        var flags = new StackPanel { Spacing = 3 };
        for (int i = 0; i < 7; i++)
        {
            int bit = 1 << i;
            var flag = new CheckBox
            {
                Content = Option(12, i),
                IsChecked = (GetParameter(CharacterParameter.FacialFeature) & bit) != 0,
                MinWidth = 53,
            };
            flag.IsCheckedChanged += (_, _) =>
                SetParameter(
                    CharacterParameter.FacialFeature,
                    flag.IsChecked == true
                        ? GetParameter(CharacterParameter.FacialFeature) | bit
                        : GetParameter(CharacterParameter.FacialFeature) & ~bit
                );
            flags.Children.Add(Field(string.Format(UiText.Character_Feature, i + 1), flag));
        }
        controls.Children.Add(flags);
        AddColorPicker(UiText.Character_Tattoo, CharacterParameter.FacialFeatureColor, 5);
        ChoiceField(UiText.Character_FacePaint, CharacterParameter.FacePaint, 24, 0, maker.Paints());
        AddFlag(UiText.Character_MirrorFacePaint, CharacterParameter.FacePaint);
        AddColorPicker(UiText.Character_PaintColor, CharacterParameter.FacePaintColor, 5, true);
    }

    void Sync(bool preserve)
    {
        syncing = true;
        try
        {
            origin.SelectedItem = origins.FirstOrDefault(o =>
                o.Race == current.Race && o.Tribe == current.Tribe && o.Gender == current.Gender
            );
            icons = maker.ChoiceIcons(current);
            Illustrate(face, 5);
            Illustrate(hair, 6);
            Illustrate(tail, 22);
            int skinId = current.Parameters.GetValueOrDefault(CharacterParameter.SkinColor, 40);
            var tones = maker.SkinColors(current).Where(t => t.Index < 192 || t.Index == skinId).ToArray();
            skin.ItemsSource = tones;
            skin.IsEnabled = tones.Length > 0;
            skin.SelectedIndex = Array.FindIndex(tones, t => t.Index == skinId);
            int Populate(ComboBox box, int key, int value)
            {
                var items = maker.Features(current, key);
                if (preserve && !items.Contains(value) && value > 0)
                    items = [value, .. items];
                if (key != 5 || preserve && value == 0)
                    items = [0, .. items];
                box.ItemsSource = items;
                box.IsEnabled = items.Length > 1;
                int choice = items.Contains(value) ? value : items.FirstOrDefault();
                box.SelectedItem = choice;
                return choice;
            }
            current = current with
            {
                Face = Populate(face, 5, current.Face),
                Hair = Populate(hair, 6, current.Hair),
                Tail = Populate(tail, 22, current.Tail),
            };
            source.Text =
                current.Npc > 0
                    ? string.Format(UiText.Character_NpcName, current.Npc, current.NpcName)
                    : string.Format(UiText.Character_ModelNumber, current.Body);
            BuildOptions();
            RefreshEquipmentGrid();
            FilterGear();
            UpdateSave();
        }
        finally
        {
            syncing = false;
        }
        Refresh();
    }

    void UpdateDyes(Slot target)
    {
        updatingDyes = true;
        try
        {
            UpdateDyeControls(target);
            visor.IsVisible =
                target == Slot.Head && maker.Visor(current.Equipment.GetValueOrDefault(target)).Enabled;
            visor.IsChecked = current.Parameters.GetValueOrDefault(CharacterParameter.Visor) != 0;
        }
        finally
        {
            updatingDyes = false;
        }
    }

    void FilterGear()
    {
        var target = selectedSlot;
        UpdateDyes(target);
        var q = gearQuery.Text?.Trim() ?? "";
        if (gear == null)
            return;
        var key = (maker.BodyFor(current), target);
        if (!available.TryGetValue(key, out var items))
            available[key] = items = gear[target].Where(i => maker.Available(current, target, i)).ToArray();
        if (!ReferenceEquals(categorySource, items))
        {
            categorySource = items;
            string CategoryName(int id)
            {
                try
                {
                    return ClientSession.Tables.ItemUICategory[id].Name.ToString();
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    return string.Format(UiText.Common_CategoryNumber, id);
                }
            }
            var groups = items
                .Select(i => i.Category)
                .Distinct()
                .Order()
                .Select(id => new Named<int>(CategoryName(id), id))
                .Prepend(new(UiText.Character_AllCategories, -1))
                .ToArray();
            gearCategory.ItemsSource = groups;
            gearCategory.SelectedIndex = 0;
            gearCategory.IsVisible = groups.Length > 2;
        }
        int category = (gearCategory.SelectedItem as Named<int>)?.Value ?? -1;
        gearList.ItemsSource = items
            .Where(i =>
                (category < 0 || i.Category == category)
                && (q == "" || i.ToString().Contains(q, StringComparison.OrdinalIgnoreCase))
            )
            .ToArray();
    }

    void Equip(Garment? item)
    {
        if (syncing)
            return;
        var target = selectedSlot;
        maker.EquipPreview(current, target, item);
        if (CharacterBuilder.SlotName(target) is { } key)
        {
            int channels = DyeChannelCount(item);
            if (channels < 2)
                current.Parameters.Remove(CharacterParameter.Dye2 + key);
            if (channels == 0)
                current.Parameters.Remove(CharacterParameter.Dye + key);
        }
        if (item == null)
            gearList.SelectedIndex = -1;
        UpdateDyes(target);
        RefreshEquipmentGrid();
        Refresh();
    }

    void Refresh(CharacterPreset? preview = null, WeaponDisplay? previousMode = null) =>
        RunOperation(async () =>
        {
            var ct = BeginOperation(UiText.Character_AssemblingCharacter);
            using var progress = loading.BeginLoad();
            previewNpc = preview;
            int pose = poseId;
            var weapons = weaponMode;
            var copy = (preview ?? current).Copy();
            viewport.View.IsVisible = preview == null;
            if (preview != null && (copy.Race is < 1 or > 8 || copy.Gender > 1))
            {
                notice.Text = UiText.Character_ThisNPCHasNoHumanAppearance;
                return;
            }
            notice.Text = UiText.Common_Loading;
            try
            {
                await Task.Delay(100, ct);
                var result = await Task.Run(() => maker.Pose(copy, pose, weapons, ct, previousMode), ct);
                var model = result.Model;
                ct.ThrowIfCancellationRequested();
                viewport.View.IsVisible = true;
                await viewport.Show(result.Scene, false, ct, result.Animation, paused);
                ct.ThrowIfCancellationRequested();
                notice.Text =
                    model.Warnings.Length == 0
                        ? string.Format(UiText.Character_PartsAndBody, model.Parts.Length, model.Body)
                        : string.Join(" · ", model.Warnings);
                notice.Text = result.Label + " · " + notice.Text;
                ToolTip.SetTip(notice, model.Paths);
                OwnerWindow.SetStatus(notice.Text + "   /   " + result.Scene.Summary);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                notice.Text = ErrorMessage(e);
            }
        });

    public override void Dispose()
    {
        base.Dispose();
        viewport.Dispose();
        foreach (var image in placeholders.Values)
            image.Dispose();
        foreach (var image in thumbnails.Values)
            image?.Dispose();
    }
}
