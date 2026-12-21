using System.IO.Compression;
using System.Net;
using SaintCoinach.Paths;
using SC = SaintCoinach.IO;

static void Check(bool ok)
{
    if (!ok)
        throw new Exception("Path discovery regression");
}
if (args.Length != 1)
    throw new ArgumentException("Supply a full client sqpack directory");
var scratch = Directory.CreateTempSubdirectory("path-scan-");
try
{
    var variants = LanguageScan
        .Expand(
            [
                "sound/voice/vo_battle/vo_battle_pc_aur_fb_en.scd",
                "sound/voice/vo_battle_chs/vo_battle_pc_ele_fa_chsc.scd",
                "sound/voice/vo_emote/7341000.scd",
                "sound/voice/vo_emote_chs/7301000.scd",
                "sound/battle/mon/3901_de.scd",
                "cut/ex5/sound/demo_ja.scd",
                "ui/icon/120000/fr/120001.tex",
                "ui/uld/logo_en_hr1.tex",
                "exd/item_0_en.exd",
                "exd/completejournal_de_0.exd",
                "common/font/font_krn_1.tex",
                "vfx/benchmark/eff/ja1.avfx",
                "vfx/benchmark/eff/de1.avfx",
                "vfx/monster/texture/en_gr.atex",
                "ui/uld/legend.tex",
            ],
            default,
            _ => true
        )
        .ToHashSet();
    foreach (
        string expected in new[]
        {
            "sound/voice/vo_battle_chs/vo_battle_pc_aur_fb_chsc.scd",
            "sound/voice/vo_emote_chs/7341000.scd",
            "sound/battle/mon/3901_chs.scd",
            "cut/ex5/sound/demo_ko.scd",
            "ui/icon/120000/chs/120001_hr1.tex",
            "ui/uld/logo_ko_hr1.tex",
            "exd/item_0_tc.exd",
            "exd/completejournal_chs_0.exd",
            "common/font/font_chn_1.tex",
            "vfx/benchmark/eff/chs1.avfx",
        }
    )
        Check(variants.Contains(expected));
    Check(!variants.Contains("vfx/monster/texture/chs_gr.atex") && !variants.Contains("ui/uld/legchsd.tex"));
    var root = scratch.FullName;
    Directory.CreateDirectory(Path.Combine(root, "Paths"));
    var baseline = Path.Combine(root, "Paths", "000000.txt");
    File.WriteAllText(baseline, "");
    var feed = PathFeed.FromCheckout(root) with { LocalApprovals = Path.Combine(root, "approved") };
    const string path = "common/graphics/bg_shader_param.spm";
    using var packs = new SC.PackCollection(args[0]);
    Check(packs.FileExists(path) && packs.DrainObservedPaths().Length == 0);
    ReferenceTests.Run(packs);
    packs.EnablePathDiscovery();
    Check(!packs.FileExists(path + ".missing") && packs.DrainObservedPaths().Length == 0);
    Check(packs.FileExists(path) && packs.TryGetFile(path, out _) && packs.GetFile(path) != null);
    Check(packs.DrainObservedPaths().SequenceEqual([path]) && packs.DrainObservedPaths().Length == 0);

    using var body = new MemoryStream();
    using (var zip = new GZipStream(body, CompressionLevel.Fastest, true))
    using (var writer = new StreamWriter(zip))
        writer.WriteLine($"# test\n{path.ToUpperInvariant()}\n{path}\ncommon/../bad\n{path}.missing");
    using var client = new HttpClient(new Fixture(body.ToArray()));
    var result = await PathImport.Download(args[0], root, feed, Console.WriteLine, default, client);
    Check(result == new ScanResult(1, 0));
    Check(!feed.Read("000000").Any() && feed.Resolve("000000", true, default)[Candidate.Hash(path)] == path);
    Check(PathImport.Import(args[0], root, feed, [path], Console.WriteLine, default) == new ScanResult(0, 0));
    File.WriteAllText(baseline, path + "\n");
    Check(feed.Resolve("000000", true, default)[Candidate.Hash(path)] == path);
    Check(PathImport.Import(args[0], root, feed, [path], Console.WriteLine, default) == new ScanResult(0, 0));
    using var bad = new HttpClient(new Fixture([1, 2, 3, 4, 5, 6, 7, 8, 9, 10]));
    try
    {
        await PathImport.Download(args[0], root, feed, Console.WriteLine, default, bad);
        throw new Exception("Invalid gzip accepted");
    }
    catch (InvalidDataException) { }
    Check(Directory.GetFiles(feed.LocalApprovals!, "*.json").Length == 1);
    Console.WriteLine("Path discovery, gzip GET, review, repeat import and local overlay passed.");
}
finally
{
    scratch.Delete(true);
}

sealed class Fixture(byte[] bytes) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.Method != HttpMethod.Get || request.RequestUri?.AbsoluteUri != PathImport.ResLoggerUrl)
            throw new Exception("Unexpected request");
        return Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
        );
    }
}
