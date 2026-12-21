using SaintCoinach.Paths;
using SC = SaintCoinach.IO;

internal static class ReferenceTests
{
    public static void Run(SC.PackCollection packs)
    {
        var references = new ResourceReferences();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Collect(string path, string source) => paths.Add(path);
        void Expect(string path)
        {
            if (!paths.Contains(path))
                throw new Exception("Missing reference: " + path);
        }

        const string line = "TEXT_VOICEMAN_07000_000010_SPEAKER";
        const string stem = "cut/ex5/sound/voicem/voiceman_07000/vo_voiceman_07000_000010";
        references.Dialogue("ex5", line, Collect);
        Expect(stem + "_f_chs.scd");
        Expect(stem + "_m_ja.scd");
        paths.Clear();
        references.Dialogue("ex5", line, Collect);
        references.Dialogue("ex5", "TEXT_BAD", Collect);
        references.KnownVoice(stem + "_m_en.scd", Collect);
        if (paths.Count != 0)
            throw new Exception("Duplicate or invalid dialogue");
        references.KnownVoice(stem + "1_m_en.scd", Collect);
        Expect(stem + "1_f_chs.scd");
        references.Dialogue("ffxiv", "TEXT_MANFST000_00083_000010_MOTHERCRYSTAL", Collect);
        Expect("cut/ffxiv/sound/manfst/manfst000/vo_manfst000_000010_m_chs.scd");

        var warnings = new List<string>();
        references.Read(
            ".pap",
            "ffxiv",
            "bad\0sound/test.scd\0vfx/test.avfx"u8.ToArray(),
            Collect,
            warnings.Add,
            default
        );
        Expect("sound/test.scd");
        Expect("vfx/test.avfx");
        if (warnings.Count == 0)
            throw new Exception("Missing malformed PAP warning");
        try
        {
            references.Read(".cutb", "ex5", [], Collect, warnings.Add, new CancellationToken(true));
            throw new Exception("Cancelled scan continued");
        }
        catch (OperationCanceledException) { }

        void CheckFile(string fileName, string expected, bool optional = false)
        {
            if (!packs.TryGetFile(fileName, out var file))
            {
                if (optional)
                    return;
                throw new Exception("Missing client fixture: " + fileName);
            }
            paths.Clear();
            new ResourceReferences().Read(
                Path.GetExtension(fileName),
                file.Pack.Id.Expansion,
                file.GetData(),
                Collect,
                message => throw new Exception(fileName + ": " + message),
                default
            );
            Expect(expected);
        }
        CheckFile(
            "cut/ffxiv/manfst/manfst00000/manfst00000.cutb",
            "cut/ffxiv/sound/manfst/manfst000/vo_manfst000_000010_m_chs.scd"
        );
        CheckFile(
            "cut/ex5/bosbyk/bosbyk00210/bosbyk00210.cutb",
            "cut/ex5/sound/voicem/voiceman_07120/vo_voiceman_07120_000010_f_chs.scd",
            optional: true
        );
        CheckFile(
            "vfx/action/ab_2ast003/eff/abi_as003c0h.avfx",
            "vfx/action/ab_2ast003/texture/glow_002f.atex"
        );
        CheckFile(
            "chara/demihuman/d0001/animation/a0001/bt_common/event/event_buddychocobo_reaction1.pap",
            "sound/battle/etc/SE_Bt_Etc_d0001_chocobo_reaction_01.scd"
        );
        Console.WriteLine(
            "CUTB dialogue and voice variants, PAP, AVFX, invalid files and cancellation passed."
        );
    }
}
