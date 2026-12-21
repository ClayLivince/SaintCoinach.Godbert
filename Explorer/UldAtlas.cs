using Godbert.Controls;
using Godbert.Desktop;

namespace Godbert.Explorer;

sealed class UldAtlas : UserControl, IDisposable
{
    readonly UldViewport viewer = new();
    readonly TextBlock info = CreateLabel("", 12, Muted);
    readonly Shell shell;
    CancellationTokenSource? request;
    UldCanvas? canvas;
    bool disposed;

    public UldAtlas(Shell owner, UldPage[] pages)
    {
        shell = owner;
        var page = CreateComboBox(pages);
        var presets = ViewerBackgrounds.Presets;
        var background = CreateComboBox(
            presets.Select(preset => preset.Name).ToArray(),
            pages[0].GlyphChannel.HasValue
                ? Array.FindIndex(presets, preset => preset.Color == 0)
                : owner.Preferences.StudioBackground
        );
        ToolTip.SetTip(background, UiText.Studio_BackgroundColor);
        void UpdateBackground()
        {
            var color = presets[Math.Clamp(background.SelectedIndex, 0, presets.Length - 1)].Color;
            viewer.Background = new SolidColorBrush(Color.FromUInt32(0xff000000 | color));
        }
        background.SelectionChanged += (_, _) => UpdateBackground();
        UpdateBackground();
        Content = GridWithRows(
            "Auto,*,Auto",
            GridWithColumns("*,Auto,Auto", page, background, viewer.ZoomSelector),
            viewer,
            info
        );
        page.SelectionChanged += (_, _) =>
        {
            if (page.SelectedItem is UldPage p)
                Load(p);
        };
        Load(pages[0]);
    }

    void Clear()
    {
        request?.Cancel();
        request?.Dispose();
        request = null;
        viewer.ClearSurface();
        canvas?.Dispose();
        canvas = null;
    }

    public void Dispose()
    {
        disposed = true;
        Clear();
    }

    async void Load(UldPage page)
    {
        if (disposed)
            return;
        Clear();
        info.Text = string.Format(UiText.Common_LoadingItem, page.Path);
        request = new();
        var ct = request.Token;
        var packs = shell.Data.Packs;
        try
        {
            var (pixels, path, scale, parts) = await Task.Run(() => page.LoadTexture(packs, ct), ct);
            if (ct.IsCancellationRequested)
                return;
            string hint = UiText.Explorer_DoubleClickToEnlargeRightClickFor;
            canvas = new(
                pixels,
                parts,
                s => info.Text = s?.ToString() ?? hint,
                (s, save) => Open(path, page.Id, scale, s, s.Crop(pixels), save)
            );
            viewer.SetSurface(canvas);
            if (canvas.Slices.Length != parts.Length)
                hint += string.Format(UiText.Explorer_OutsideTexture, parts.Length - canvas.Slices.Length);
            info.Text = hint;
        }
        catch (Exception e)
        {
            if (!ct.IsCancellationRequested)
                info.Text = e.Message;
        }
    }

    void Open(string path, uint texture, int scale, UldSlice s, Pixels crop, bool save)
    {
        void Export() =>
            shell.RunTask(async () =>
            {
                if (
                    await shell.ChooseSavePath(
                        $"{Path.GetFileNameWithoutExtension(path)}_{s.Group}_{s.Index}.png"
                    )
                    is not { } target
                )
                    return;
                await Task.Run(() => Pictures.SavePng(crop, target));
                shell.SetStatus(string.Format(UiText.Common_FileSaved, target));
            });
        if (save)
        {
            Export();
            return;
        }
        var bitmap = crop.Bitmap();
        var preview = new Image { Source = bitmap, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapInterpolationMode(
            preview,
            Avalonia.Media.Imaging.BitmapInterpolationMode.None
        );
        var window = new Window
        {
            Title = string.Format(UiText.Common_WindowTitle, s),
            Width = 540,
            Height = 480,
            Background = viewer.Background,
            Content = CreateCard(
                GridWithRows(
                    "*,Auto,Auto,Auto",
                    new Border { Background = viewer.Background, Child = preview },
                    CreateLabel(string.Format(UiText.Explorer_TextureDetails, texture, path, scale)),
                    CreateLabel(
                        string.Format(
                            UiText.Explorer_SliceDetails,
                            s,
                            s.X / scale,
                            s.Y / scale,
                            s.W / scale,
                            s.H / scale
                        )
                    ),
                    CreateButton(UiText.Explorer_ExportPNG, Export, true)
                )
            ),
        };
        window.Closed += (_, _) => bitmap.Dispose();
        window.Show(shell);
    }
}
