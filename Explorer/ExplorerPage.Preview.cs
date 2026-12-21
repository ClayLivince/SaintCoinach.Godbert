using System.Text;
using Godbert.Controls;
using Godbert.Studio.Animation;
using Godbert.Studio.Viewport;
using SaintCoinach.Sound;

namespace Godbert.Explorer;

sealed partial class ExplorerPage
{
    ScdFile? sound;
    AudioTrackList? tracks;
    UldAtlas? atlas;
    bool preferHighResolutionUld;

    CheckBox CreateUldResolutionSelector() =>
        new()
        {
            Content = UiText.Icons_Hr1,
            IsChecked = preferHighResolutionUld,
            VerticalAlignment = VerticalAlignment.Center,
        };

    UldLayoutView? layoutView;
    ModelViewport? model;
    PicturePane? picture;
    CutscenePanel? cutscene;
    PlaybackPanel? motion;
    CancellationTokenSource? preview;

    internal void StopAudio()
    {
        tracks?.StopAudio();
    }

    void ClearPreview()
    {
        preview?.Cancel();
        preview?.Dispose();
        preview = null;
        StopAudio();
        sound = null;
        tracks = null;
        atlas?.Dispose();
        atlas = null;
        layoutView?.Dispose();
        layoutView = null;
        model?.Dispose();
        model = null;
        cutscene?.Dispose();
        cutscene = null;
        motion?.Dispose();
        motion = null;
        picture?.Dispose();
        picture = null;
        display.Content = null;
    }

    Control AudioTracks(ScdFile source, TextBox meta, string path)
    {
        sound = source;
        tracks = new AudioTrackList(OwnerWindow, source, path, Lifetime.Token);
        meta.Text += tracks.Details;
        return tracks;
    }

    Control HexView(SC.File file, CancellationToken ct)
    {
        const int size = 4096;
        long offset = 0,
            length = 0;
        int serial = 0;
        var data = CreateOutputBox();
        data.TextWrapping = TextWrapping.NoWrap;
        data.FontSize = 12;
        ScrollViewer.SetHorizontalScrollBarVisibility(
            data,
            Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
        );
        var position = CreateTextBox(UiText.Explorer_HexOffset, "00000000");
        var label = CreateLabel("", 12, Muted);
        var text = new CheckBox { Content = UiText.Explorer_UTF8 };
        byte[]? buffer = null;
        bool initialized = false;
        var previous = new Button { Content = "‹" };
        var next = new Button { Content = "›" };
        previous.Click += (_, _) => Read(offset - size);
        next.Click += (_, _) => Read(offset + size);
        void Read(long start)
        {
            if (ct.IsCancellationRequested)
                return;
            var id = ++serial;
            previous.IsEnabled = next.IsEnabled = false;
            RunOperation(async () =>
            {
                try
                {
                    var block = await Task.Run(
                        () =>
                        {
                            long total;
                            if (file is SC.FileDefault raw)
                                total = raw.UncompressedLength;
                            else
                            {
                                buffer ??= AssetData.Extract(file);
                                total = buffer.LongLength;
                            }
                            var first = Math.Clamp(start, 0, Math.Max(0, total - 1)) / size * size;
                            byte[] bytes = file is SC.FileDefault binary
                                ? binary.ReadRange(first, size)
                                : buffer!.AsSpan((int)first, (int)Math.Min(size, total - first)).ToArray();
                            return (bytes, first, total);
                        },
                        ct
                    );
                    if (ct.IsCancellationRequested || serial != id)
                        return;
                    offset = block.first;
                    length = block.total;
                    data.Text =
                        text.IsChecked == true
                            ? Encoding.UTF8.GetString(block.bytes)
                            : Asset.Hex(block.bytes, offset: offset);
                    data.CaretIndex = 0;
                    position.Text = offset.ToString("X8");
                    label.Text = string.Format(UiText.Explorer_ByteCount, length);
                    previous.IsEnabled = offset > 0;
                    next.IsEnabled = offset + size < length;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    data.Text = ErrorMessage(ex);
                }
            });
        }
        OnEnterPressed(
            position,
            () =>
            {
                if (
                    long.TryParse(
                        position.Text,
                        System.Globalization.NumberStyles.HexNumber,
                        null,
                        out var address
                    )
                )
                    Read(address);
            }
        );
        text.IsCheckedChanged += (_, _) => Read(offset);
        data.Loaded += (_, _) =>
        {
            if (!initialized)
            {
                initialized = true;
                Read(0);
            }
        };
        return GridWithRows(
            "Auto,*",
            GridWithColumns("Auto,100,Auto,*,Auto", previous, position, next, label, text),
            data
        );
    }

    async Task Preview()
    {
        ClearPreview();
        if (picked is not { } item)
        {
            info.Text = "";
            return;
        }
        info.Text = Path.GetFileName(item.DisplayPath);
        ToolTip.SetTip(info, item.DisplayPath);
        preview = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        var ct = preview.Token;
        var tabs = new TabControl();
        var entries = new List<TabItem>();
        TabItem? audioTab = null;
        void Add(string name, Control content) =>
            entries.Add(new TabItem { Header = name, Content = content });
        var meta = CreateOutputBox();
        meta.Text = string.Format(UiText.Explorer_FileMetadata, item.Path, item.Dat, item.Offset, item.Key);
        display.Content = CreateLabel(UiText.Common_Loading, 13, Muted);
        await gate.WaitAsync(ct);
        try
        {
            var (file, displayPath) = await Task.Run(
                () =>
                {
                    var opened = item.Open();
                    return (opened, item.ResolveDisplayPath(opened));
                },
                ct
            );
            ct.ThrowIfCancellationRequested();
            info.Text = Path.GetFileName(displayPath);
            ToolTip.SetTip(info, displayPath);
            meta.Text = string.Format(
                UiText.Explorer_FileMetadata,
                displayPath,
                item.Dat,
                item.Offset,
                item.Key
            );
            var ext = Path.GetExtension(displayPath).ToLowerInvariant();
            var header = file.CommonHeader;
            meta.Text += string.Format(
                UiText.Explorer_PackDetails,
                file.Pack.Id.TypeKey,
                file.Pack.Id.ExpansionKey,
                file.Pack.Id.Number,
                header.FileType,
                header.Length,
                header.GetBuffer().Length
            );
            if (file is SC.FileDefault binary)
                meta.Text += string.Format(UiText.Explorer_DecodedBytes, binary.UncompressedLength);
            if (item.Folder != null)
                meta.Text += string.Format(UiText.Explorer_FolderHash, item.Folder);
            if (!item.Path.StartsWith('~'))
                meta.Text += string.Format(UiText.Explorer_PathHash, SC.Hash.Compute(item.Path));
            string format = ext.Length > 1 ? ext[1..].ToUpperInvariant() : header.FileType.ToString();
            AssetInspector.Description? inspection = null;
            try
            {
                if (file is SaintCoinach.Graphics.ModelFile mdl)
                {
                    format = "MDL";
                    model = new ModelViewport(OwnerWindow);
                    Add(UiText.Explorer_Model3D, model.View);
                    var scene = await Task.Run(() => Scene.FromModel(mdl, ct), ct);
                    ct.ThrowIfCancellationRequested();
                    await model.Show(scene, false, ct);
                    meta.Text += "\n" + scene.Summary;
                    inspection = await Task.Run(
                        () => AssetInspector.DescribeModel(mdl.GetModelDefinition(), scene),
                        ct
                    );
                }
                else if (await Task.Run(() => TextureDecoder.Open(file, displayPath), ct) is { } texture)
                {
                    var pic = await Task.Run(() => TextureDecoder.Decode(texture, 1536, ct), ct);
                    ct.ThrowIfCancellationRequested();
                    format = string.Format(
                        UiText.Explorer_Texture,
                        texture.Format,
                        texture.Width,
                        texture.Height
                    );
                    picture = new PicturePane();
                    picture.Show(pic);
                    var mip = new ComboBox();
                    var layer = new ComboBox();
                    var channel = new ComboBox();
                    mip.ItemsSource = Enumerable
                        .Range(0, texture.Levels)
                        .Select(i => string.Format(UiText.Explorer_Mip, i))
                        .ToArray();
                    mip.SelectedIndex = 0;
                    channel.ItemsSource = new[]
                    {
                        UiText.Explorer_RGBA,
                        UiText.Explorer_RGB,
                        UiText.Explorer_Red,
                        UiText.Common_Green,
                        UiText.Explorer_Blue,
                        UiText.Explorer_Alpha,
                    };
                    channel.SelectedIndex = 0;
                    int generation = 0;
                    bool updating = false;
                    void Layers()
                    {
                        updating = true;
                        int count = texture.Layers(mip.SelectedIndex);
                        layer.ItemsSource = Enumerable
                            .Range(0, count)
                            .Select(i => string.Format(UiText.Explorer_Layer, i))
                            .ToArray();
                        layer.SelectedIndex = 0;
                        layer.IsVisible = count > 1;
                        updating = false;
                    }
                    Layers();
                    void DrawTexture()
                    {
                        int level = mip.SelectedIndex,
                            index = layer.SelectedIndex,
                            mode = channel.SelectedIndex;
                        if (updating || ct.IsCancellationRequested || level < 0 || index < 0 || mode < 0)
                            return;
                        int request = ++generation;
                        RunOperation(async () =>
                        {
                            var pixels = await Task.Run(
                                () =>
                                {
                                    ct.ThrowIfCancellationRequested();
                                    var src =
                                        level == 0 && index == 0
                                            ? pic
                                            : TextureDecoder.Subresource(texture, level, index, 1536, ct);
                                    if (mode == 0)
                                        return src;
                                    var data = src.Bgra.AsSpan(0, src.Width * src.Height * 4).ToArray();
                                    int component = mode switch
                                    {
                                        2 => 2,
                                        3 => 1,
                                        4 => 0,
                                        _ => 3,
                                    };
                                    for (int i = 0; i < data.Length; i += 4)
                                    {
                                        if (mode > 1)
                                            data[i] = data[i + 1] = data[i + 2] = data[i + component];
                                        data[i + 3] = 255;
                                    }
                                    return src with { Bgra = data };
                                },
                                ct
                            );
                            if (request == generation && !ct.IsCancellationRequested)
                                picture?.Show(pixels);
                        });
                    }
                    mip.SelectionChanged += (_, _) =>
                    {
                        if (mip.SelectedIndex >= 0)
                        {
                            Layers();
                            DrawTexture();
                        }
                    };
                    layer.SelectionChanged += (_, _) => DrawTexture();
                    channel.SelectionChanged += (_, _) => DrawTexture();
                    Add(
                        UiText.Explorer_Image,
                        GridWithRows(
                            "*,Auto,Auto",
                            picture.View,
                            HorizontalStack(mip, layer, channel),
                            HorizontalStack(
                                CreateButton(
                                    UiText.Explorer_SaveOriginalPng,
                                    () => RunOperation(ConvertFile)
                                ),
                                CreateButton(UiText.Explorer_DDS, () => RunOperation(ExportDds))
                            )
                        )
                    );
                }
                else
                {
                    var kind = file is SC.FileDefault raw
                        ? await Task.Run(() => AssetData.Identify(raw.ReadPrefix(16)), ct)
                        : AssetKind.Other;
                    if (kind != AssetKind.Other)
                        format = kind.ToString().ToUpperInvariant();
                    if (kind == AssetKind.Scd || ext == ".scd")
                    {
                        if (header.Length > 128L << 20)
                            throw new IOException(UiText.Explorer_LargeSCDUseExtract);
                        var scd = await Task.Run(() => new ScdFile(file), ct);
                        ct.ThrowIfCancellationRequested();
                        Add(UiText.Explorer_Audio, AudioTracks(scd, meta, displayPath));
                        audioTab = entries[^1];
                    }
                    else if (ext == ".exh")
                    {
                        var description = await Task.Run(() => Asset.HeaderPreview(file, displayPath), ct);
                        var body = CreateOutputBox();
                        body.Text = description;
                        Add(UiText.Explorer_Columns, body);
                    }
                    else if (header.Length <= 48L << 20)
                    {
                        var bytes = await Task.Run(() => Asset.Data(file), ct);
                        ct.ThrowIfCancellationRequested();
                        if (kind == AssetKind.Other)
                            kind = AssetData.Identify(bytes);
                        if (
                            ext == ".pcb"
                            && await Task.Run(() => Scene.FromCollision(bytes, ct), ct) is { } collisionScene
                        )
                        {
                            ct.ThrowIfCancellationRequested();
                            model = new ModelViewport(OwnerWindow);
                            Add(UiText.Common_Collision, model.View);
                            await model.Show(collisionScene, false, ct);
                            meta.Text += "\n" + collisionScene.Summary;
                        }
                        if (bytes.AsSpan().StartsWith("CUTB"u8))
                        {
                            var sequence = await Task.Run(
                                () => new CutsceneSequence(CutbFile.Read(bytes)),
                                ct
                            );
                            ct.ThrowIfCancellationRequested();
                            cutscene = new CutscenePanel(
                                ClientSession,
                                sequence,
                                ct,
                                OwnerWindow
                                    .Preferences.Characters.GetValueOrDefault(
                                        OwnerWindow.Preferences.SelectedCharacter
                                    )
                                    ?.Copy(),
                                displayPath,
                                (sheet, id) => OwnerWindow.OpenSheet(sheet, id)
                            );
                            Add(UiText.Common_Cutscene, cutscene);
                            format = "CUTB";
                        }
                        if (kind == AssetKind.Avfx || kind == AssetKind.Pap && PapFile.CanPlay(bytes))
                        {
                            motion = new PlaybackPanel(
                                ClientSession.Packs,
                                bytes,
                                () => null,
                                path: displayPath,
                                inline: true
                            );
                            Add(UiText.Explorer_Model3D, motion);
                        }
                        if (ext == ".hwc")
                        {
                            picture = new PicturePane();
                            picture.Show(UiImages.Cursor(bytes));
                            Add(UiText.Explorer_Cursor, picture.View);
                            format = "HWC";
                        }
                        bool icons = bytes.AsSpan().StartsWith("gftd0100"u8);
                        bool font = bytes.AsSpan().StartsWith("fcsv"u8);
                        if (kind == AssetKind.Uld || icons || font)
                        {
                            var pages = await Task.Run(
                                () =>
                                    icons ? UiImages.ControllerSheets(bytes, ClientSession.Packs)
                                    : font ? UiImages.FontSheets(displayPath, bytes)
                                    : UldPage.Read(bytes),
                                ct
                            );
                            if (icons)
                                format = "GFD";
                            if (font)
                                format = "FDT";
                            ct.ThrowIfCancellationRequested();
                            var atlasResolution =
                                kind == AssetKind.Uld ? CreateUldResolutionSelector() : null;
                            if (atlasResolution != null)
                                atlasResolution.IsCheckedChanged += (_, _) =>
                                    preferHighResolutionUld = atlasResolution.IsChecked == true;
                            if (pages.Length > 0)
                            {
                                atlas = new UldAtlas(OwnerWindow, pages, atlasResolution);
                                Add(UiText.Explorer_Atlas, atlas);
                            }
                            if (atlasResolution != null)
                            {
                                try
                                {
                                    var session = ClientSession;
                                    var document = await Task.Run(() => UldFile.Read(bytes), ct);
                                    UldLayout BuildLayout(bool highResolution, CancellationToken token) =>
                                        UldLayout.Build(
                                            document,
                                            highResolution
                                                ? pages
                                                    .Select(page => page with { PreferHighResolution = true })
                                                    .ToArray()
                                                : pages,
                                            session.Packs,
                                            session.GameData,
                                            token
                                        );
                                    var layout = await Task.Run(
                                        () => BuildLayout(preferHighResolutionUld, ct),
                                        ct
                                    );
                                    ct.ThrowIfCancellationRequested();
                                    if (layout.Elements.Length > 0)
                                    {
                                        var layoutResolution = CreateUldResolutionSelector();
                                        atlasResolution.IsCheckedChanged += (_, _) =>
                                            layoutResolution.IsChecked = atlasResolution.IsChecked;
                                        layoutResolution.IsCheckedChanged += (_, _) =>
                                            atlasResolution.IsChecked = layoutResolution.IsChecked;
                                        layoutView = new UldLayoutView(
                                            OwnerWindow,
                                            displayPath,
                                            layout,
                                            layoutResolution,
                                            BuildLayout
                                        );
                                        entries.Insert(
                                            0,
                                            new TabItem
                                            {
                                                Header = UiText.Explorer_Layout,
                                                Content = layoutView,
                                            }
                                        );
                                    }
                                    foreach (var missing in layout.MissingTextures)
                                        meta.Text += string.Format(UiText.Explorer_Preview, missing);
                                }
                                catch (Exception error)
                                    when (error is not (OperationCanceledException or OutOfMemoryException))
                                {
                                    meta.Text += string.Format(UiText.Explorer_Preview, error.Message);
                                }
                            }
                        }
                        if (ext is ".txt" or ".xml" or ".json" or ".exl" or ".csv")
                        {
                            var text = CreateOutputBox();
                            text.Text = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 128 * 1024));
                            Add(UiText.Explorer_Text, text);
                        }
                        inspection = await Task.Run(
                            () => AssetInspector.Describe(displayPath, bytes, ct),
                            ct
                        );
                        if (ext == ".luab")
                        {
                            var text = CreateOutputBox();
                            text.TextWrapping = TextWrapping.NoWrap;
                            try
                            {
                                var lua = await LuabFile.DecompileAsync(bytes, ct);
                                ct.ThrowIfCancellationRequested();
                                text.Text = lua.Source;
                                Add(
                                    UiText.Explorer_Lua,
                                    GridWithRows(
                                        "Auto,*",
                                        GridWithColumns(
                                            "*,Auto",
                                            CreateLabel(
                                                string.Format(
                                                    UiText.Explorer_LuaPreviewSummary,
                                                    lua.Functions,
                                                    lua.Disassembled
                                                )
                                            ),
                                            HorizontalStack(
                                                CreateButton(
                                                    UiText.Explorer_CopyLua,
                                                    () => OwnerWindow.Copy(lua.Source)
                                                ),
                                                CreateButton(
                                                    UiText.Explorer_SaveLua,
                                                    () =>
                                                        RunOperation(() =>
                                                            SaveLua(displayPath, lua, Lifetime.Token)
                                                        )
                                                )
                                            )
                                        ),
                                        text
                                    )
                                );
                            }
                            catch (Exception ex) when (!ct.IsCancellationRequested)
                            {
                                text.Text = string.Format(UiText.Explorer_LuaRecoveryFailed, ex.Message);
                                Add(UiText.Explorer_Lua, text);
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                ct.ThrowIfCancellationRequested();
                meta.Text += string.Format(UiText.Explorer_Preview, ErrorMessage(ex));
                if (model != null)
                {
                    model.Dispose();
                    model = null;
                    entries.Clear();
                }
            }
            ct.ThrowIfCancellationRequested();
            meta.Text += string.Format(UiText.Explorer_Format, format);
            void OpenRelated(string link)
            {
                if (item.Path.Contains('/') && !item.Path.StartsWith('~'))
                {
                    references.Push(item.Path);
                    nextReferences.Clear();
                    OwnerWindow.UpdateArrows();
                }
                filter.Text = link;
                OpenPath();
            }
            if (inspection?.Nodes is { Length: > 0 } nodes)
            {
                var tree = new Outline(row =>
                {
                    if (row.Link is not { } link)
                        return;
                    OpenRelated(link);
                });
                tree.Reset(nodes.Select(Part.FromNode));
                Add(UiText.Explorer_Structure, tree);
            }
            Control metadata = meta;
            if (inspection?.RelatedFiles is { Length: > 0 } files)
            {
                var related = new ListBox { ItemsSource = files };
                void FollowRelated()
                {
                    if (related.SelectedItem is string link)
                        OpenRelated(link);
                }
                related.DoubleTapped += (_, _) => FollowRelated();
                related.KeyDown += (_, args) =>
                {
                    if (args.Key == Avalonia.Input.Key.Enter)
                        FollowRelated();
                };
                metadata = GridWithRows(
                    "*,Auto,*",
                    meta,
                    CreateLabel(string.Format(UiText.Explorer_RelatedFiles, files.Length)),
                    related
                );
            }
            Add(UiText.Explorer_HexTab, HexView(file, ct));
            Add(
                UiText.Explorer_Meta,
                ext is ".exh" or ".exd"
                    ? GridWithRows("Auto,*", CreateButton(UiText.Common_OpenSheet, OpenSheet), metadata)
                    : metadata
            );
            tabs.ItemsSource = entries;
            tabs.SelectedIndex = 0;
            tabs.SelectionChanged += (_, _) =>
            {
                if (tabs.SelectedItem != audioTab)
                    StopAudio();
            };
            display.Content = tabs;
            OwnerWindow.SetStatus(displayPath);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is not OutOfMemoryException)
        {
            meta.Text += "\n\n" + ErrorMessage(ex);
            display.Content = meta;
        }
        finally
        {
            gate.Release();
        }
    }
}
