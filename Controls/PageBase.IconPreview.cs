using Avalonia.Interactivity;

namespace Godbert.Controls;

abstract partial class PageBase
{
    protected async Task ShowIcon(
        int id,
        bool hq = false,
        int[]? context = null,
        Language? language = null,
        Action<int>? selected = null
    )
    {
        var ids = context ?? [id];
        int index = Array.IndexOf(ids, id);
        if (index < 0)
            return;
        var hr = new CheckBox
        {
            Content = UiText.Icons_Hr1,
            IsChecked = OwnerWindow.Preferences.DataIconHighRes,
        };
        using var viewport = new PictureViewport(limitInitial: true);
        var note = CreateLabel("", 12, Muted);
        var counter = CreateLabel("", 13);
        var zoom = new Slider
        {
            Minimum = .1,
            Maximum = 1600,
            Value = 100,
        };
        var percent = CreateLabel("100%", 12, Muted);
        var dialog = new Window
        {
            Title = string.Format(UiText.Common_IconNumber, id),
            Width = OwnerWindow.Preferences.IconWindowWidth,
            Height = OwnerWindow.Preferences.IconWindowHeight,
            MinWidth = 490,
            MinHeight = 350,
            Background = CanvasBg,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        int request = 0;
        var lang = language ?? ClientSession.Language;
        Pixels? displayed = null;
        bool updating = false;
        viewport.ZoomChanged += value =>
        {
            updating = true;
            zoom.Value = value * 100;
            percent.Text = $"{value * 100:0.#}%";
            updating = false;
        };
        zoom.ValueChanged += (_, _) =>
        {
            if (!updating)
                viewport.Scale(zoom.Value / 100 / viewport.Zoom);
        };
        var screen = OwnerWindow.Screens.ScreenFromVisual(OwnerWindow);
        if (screen != null)
        {
            dialog.Width = Math.Min(dialog.Width, screen.WorkingArea.Width / screen.Scaling - 32);
            dialog.Height = Math.Min(dialog.Height, screen.WorkingArea.Height / screen.Scaling - 80);
        }
        dialog.SizeChanged += (_, e) =>
        {
            if (
                dialog.WindowState != WindowState.Normal
                || e.NewSize.Width < dialog.MinWidth
                || e.NewSize.Height < dialog.MinHeight
            )
                return;
            OwnerWindow.Preferences.IconWindowWidth = e.NewSize.Width;
            OwnerWindow.Preferences.IconWindowHeight = e.NewSize.Height;
        };
        var copy = CreateButton(UiText.Icons_CopyImage, () => RunOperation(CopyImage));
        async Task CopyImage()
        {
            if (displayed is not { } pixels)
                return;
            await Pictures.CopyImage(dialog, pixels);
            if (displayed == pixels)
                note.Text = string.Format(UiText.Icons_Copied, pixels.Info.Split("    ")[0]);
        }
        var prev = new Button();
        var next = new Button();
        var export = CreateButton(UiText.Icons_ExportPNG, () => RunOperation(Export));
        Glyph.Set(prev, "\uF053", UiText.Icons_PreviousIcon);
        Glyph.Set(next, "\uF054", UiText.Icons_NextIcon);
        prev.Click += (_, _) => Move(-1);
        next.Click += (_, _) => Move(1);
        var nav = HorizontalStack(prev, next);
        nav.IsVisible = ids.Length > 1;
        dialog.Content = CreateCard(
            GridWithRows(
                "Auto,*,Auto,Auto",
                GridWithColumns("Auto,*,Auto", nav, counter, HorizontalStack(hr, export, copy)),
                viewport,
                GridWithColumns("*,50", zoom, percent),
                note
            )
        );
        void Move(int step)
        {
            if (index + step < 0 || index + step >= ids.Length)
                return;
            index += step;
            id = ids[index];
            selected?.Invoke(id);
            RunOperation(Refresh);
        }
        dialog.AddHandler(
            InputElement.KeyDownEvent,
            (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    dialog.Close();
                    e.Handled = true;
                    return;
                }
                if (e.Key is not (Key.Left or Key.Right))
                    return;
                Move(e.Key == Key.Left ? -1 : 1);
                e.Handled = true;
            },
            RoutingStrategies.Tunnel,
            true
        );
        async Task Export()
        {
            if (displayed is not { } pixels)
                return;
            int current = id;
            var file = await dialog.StorageProvider.SaveFilePickerAsync(
                new() { SuggestedFileName = $"{current:D6}.png", ShowOverwritePrompt = true }
            );
            if (file?.TryGetLocalPath() is not string path)
                return;
            var ct = stop.Token;
            await Task.Run(() => Pictures.SavePng(pixels, path), ct);
        }
        async Task Refresh()
        {
            int ticket = ++request,
                current = id;
            bool high = hr.IsChecked == true;
            dialog.Title = string.Format(UiText.Common_IconNumber, current);
            prev.IsEnabled = index > 0;
            next.IsEnabled = index < ids.Length - 1;
            counter.Text =
                ids.Length > 1 ? $"{current:D6}   {index + 1:N0} / {ids.Length:N0}" : $"{current:D6}";
            viewport.Dispose();
            displayed = null;
            copy.IsEnabled = export.IsEnabled = false;
            note.Text = UiText.Common_Loading;
            var ct = stop.Token;
            try
            {
                var pixels = await Task.Run(
                    () => IconHelper.LoadIcon(ClientSession.Packs, lang, current, high, hq, 0, ct),
                    ct
                );
                if (ct.IsCancellationRequested || ticket != request)
                    return;
                viewport.Show(pixels);
                displayed = pixels;
                copy.IsEnabled = export.IsEnabled = true;
                note.Text = pixels.Info.Split("    ")[0];
                ToolTip.SetTip(note, pixels.Info);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (!ct.IsCancellationRequested && ticket == request)
                    note.Text = ErrorMessage(e);
            }
        }
        hr.IsCheckedChanged += (_, _) =>
        {
            OwnerWindow.Preferences.DataIconHighRes = hr.IsChecked == true;
            OwnerWindow.Preferences.Save();
            RunOperation(Refresh);
        };
        RunOperation(Refresh);
        try
        {
            await dialog.ShowDialog(OwnerWindow);
        }
        finally
        {
            stop.Cancel();
            OwnerWindow.Preferences.Save();
        }
    }
}
