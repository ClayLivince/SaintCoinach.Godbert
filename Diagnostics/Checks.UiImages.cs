using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    void CheckUiImages()
    {
        using var game = new Session(
            root,
            Environment.GetCommandLineArgs().Last(),
            Language.ChineseSimplified
        );
        byte[] cursor = new byte[16384];
        cursor[0] = 1;
        cursor[1] = 2;
        cursor[2] = 3;
        cursor[3] = 4;
        Require(
            UiImages.Cursor(cursor).Bgra.Take(4).SequenceEqual(new byte[] { 2, 3, 4, 1 }),
            "cursor channels"
        );
        var icons = new Dictionary<ushort, UiImages.Icon>
        {
            { 1, new(1, 0, 0, 0, 0, 2) },
            { 2, new(2, 0, 0, 1, 1, 1) },
        };
        Require(UiImages.Resolve(icons, 1) == null, "redirect cycle");
        icons[2] = icons[2] with { Redirect = 0 };
        Require(UiImages.Resolve(icons, 1)?.Id == 2, "redirect");
        int sheets = 0,
            fonts = 0;
        foreach (var file in game.Packs.GetPack(new SC.PackIdentifier(0, 0, 0)))
        {
            if (file is not SC.FileDefault f || f.UncompressedLength > 1024 * 1024)
                continue;
            var data = f.GetData();
            if (data.AsSpan().StartsWith("fcsv"u8))
            {
                var pages = UiImages.FontSheets("sample.fdt", data);
                Require(pages.Length > 0 && pages.All(x => x.GlyphChannel is >= 0 and < 4), "glyph channels");
                fonts++;
            }
            if (!data.AsSpan().StartsWith("gftd0100"u8))
                continue;
            foreach (var page in UiImages.ControllerSheets(data, game.Packs))
            {
                var (image, path, _, parts) = page.LoadTexture(game.Packs, token);
                Log($"{path} {parts.Count(x => x.Fits(image))}/{parts.Length}");
                Require(parts.Length > 0 && parts.All(x => x.Fits(image)), "icon bounds");
                sheets++;
            }
        }
        const string axis = "common/font/AXIS_12.fdt";
        if (game.Packs.TryGetFile(axis, out var font))
        {
            foreach (var page in UiImages.FontSheets(axis, font.GetData()))
            {
                var (image, path, _, parts) = page.LoadTexture(game.Packs, token);
                Require(parts.All(p => p.Fits(image)), "glyph bounds");
                if (parts.FirstOrDefault(p => p.Character == "A") is { } glyph)
                {
                    var alpha = glyph.Crop(image).Bgra.Where((_, i) => i % 4 == 3).ToArray();
                    Require(alpha.Max() > alpha.Min(), "empty glyph");
                    Log($"Glyph A {path} channel {page.GlyphChannel}");
                }
            }
        }
        Log($"FDT {fonts}");
        Require(fonts > 0 && sheets > 0, "FDT and GFD sheets");
        Log("DONE");
    }
}
