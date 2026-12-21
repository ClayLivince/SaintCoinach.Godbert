using Avalonia.Input.Platform;
using Avalonia.Platform;
using Godbert.Workspace;

namespace Godbert.Controls;

static class Pictures
{
    public static unsafe Bitmap Bitmap(this Pixels pixels)
    {
        var (Width, Height, Bgra, _) = pixels;
        if (Width <= 0 || Height <= 0 || Bgra.LongLength < 4L * Width * Height)
            throw new InvalidDataException(UiText.Image_InvalidPixels);
        fixed (byte* p = Bgra)
            return new Bitmap(
                PixelFormat.Bgra8888,
                AlphaFormat.Unpremul,
                (IntPtr)p,
                new PixelSize(Width, Height),
                new Vector(96, 96),
                Width * 4
            );
    }

    public static Pixels LoadIcon(Session s, int id, bool high, bool hq, int bound, CancellationToken ct) =>
        IconHelper.LoadIcon(s.Packs, s.Language, id, high, hq, bound, ct);

    public static int[] Scan(Session s, CancellationToken ct) => IconHelper.Scan(s.Packs, s.Language, ct);

    public static async Task CopyImage(TopLevel owner, Pixels pixels)
    {
        var clipboard =
            owner.Clipboard ?? throw new InvalidOperationException(UiText.Image_ClipboardUnavailable);
        await clipboard.SetBitmapAsync(pixels.Bitmap());
        if (OperatingSystem.IsWindows())
            await clipboard.FlushAsync();
    }

    public static void SavePng(Pixels p, string path)
    {
        using var b = p.Bitmap();
        b.Save(path, new PngBitmapEncoderOptions());
    }
}
