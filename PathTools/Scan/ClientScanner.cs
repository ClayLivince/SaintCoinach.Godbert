using SaintCoinach.Ex;
using SaintCoinach.Inspection;
using SC = SaintCoinach.IO;

namespace SaintCoinach.Paths;

public static class ClientScanner
{
    public static void Run(
        string[] args,
        Action<string> log,
        CancellationToken token = default,
        PathFeed? feed = null,
        string? definitions = null,
        Action<Proposal>? collect = null,
        List<Proposal>? recheck = null,
        Action<int, int>? reportProgress = null
    )
    {
        if (
            args.Length != 3
            && !(args.Length == 5 && args[3] == "--verify")
            && !(args.Length == 4 && args[3] == "--tables")
        )
            throw new ArgumentException("Scan GAME OUTPUT SEED_DIRECTORY [--verify proposal.json]");
        string output = args[1],
            seed = args[2];
        if (args.Length == 3 && Directory.Exists(Path.Combine(output, "proposals")))
            throw new IOException("Choose a new output directory.");
        if (args.Length == 3 && feed == null && !Directory.Exists(seed))
            throw new DirectoryNotFoundException(seed);
        Directory.CreateDirectory(output);
        var client = Path.GetFullPath(args[0]);
        var root = SC.PackCollection.ResolveDataDirectory(client);
        using var packs = new SC.PackCollection(root);
        var installed = packs
            .InstalledPacks()
            .Select(x => x.Identifier)
            .Select(id => $"{id.TypeKey:x2}{id.ExpansionKey:x2}{id.Number:x2}")
            .ToHashSet();
        var hits = new Dictionary<(string Pack, string Path), (string Proof, string Source)>();
        using var warnings = File.CreateText(Path.Combine(output, "warnings.log"));
        var inspect = new Queue<(string Path, SC.File File, int Depth)>();
        var scanned = new HashSet<(SC.Pack, byte, long)>();
        var recursive = new HashSet<string>
        {
            ".uld",
            ".tmb",
            ".sgb",
            ".lvb",
            ".lgb",
            ".envb",
            ".essb",
            ".svb",
            ".mtrl",
        };
        string? Verify(string path, string source, int depth = 0)
        {
            token.ThrowIfCancellationRequested();
            if (!SC.PackIdentifier.TryGet(path, out var id))
                return null;
            string pack = $"{id.TypeKey:x2}{id.ExpansionKey:x2}{id.Number:x2}";
            if (!installed.Contains(pack))
                return null;
            if (hits.TryGetValue((pack, path), out var found))
                return found.Proof;
            if (
                !packs.TryGetPack(path, out var archive)
                || !archive.TryConfirmPath(path, out var entry, out var proof)
            )
                return null;
            if (Candidate.Hash(path) != SC.Hash.Compute(path))
                throw new InvalidDataException("CRC disagreement");
            hits[(pack, path)] = (proof, source);
            string extension = Path.GetExtension(path);
            if (
                args.Length == 3
                && (IsReferenceFile(extension) || depth < 2 && recursive.Contains(extension))
                && !scanned.Contains((archive, entry.DatFile, entry.Offset))
            )
            {
                try
                {
                    inspect.Enqueue((path, archive.Source.GetFile(path), depth));
                }
                catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
                {
                    warnings.WriteLine($"{path} {e.Message}");
                }
            }
            return proof;
        }
        if (args.Length == 5 && args[3] == "--verify")
        {
            foreach (var proposal in recheck ?? [Proposal.Parse(File.ReadAllBytes(args[4]))])
            foreach (var c in proposal.Paths)
            {
                var proof = Verify(c.Path, "review");
                if (
                    proof == null
                    || recheck != null && proof != "both"
                    || !hits.ContainsKey((c.Pack, c.Path))
                )
                    throw new InvalidDataException("Unconfirmed " + c.Path);
                log($"{proof} {c.Pack} {c.Path}");
            }
            return;
        }
        void Add(string raw, string source, int depth = 0)
        {
            var p = raw.Trim().Replace((char)92, '/').ToLowerInvariant();
            if (
                !p.Contains('/')
                || p.Contains("..")
                || p.Length > 512
                || p.Any(c => c < ' ' || c > '~' || ":*?\"<>|".Contains(c))
            )
                return;
            Verify(p, source, depth);
            if (p.StartsWith("ui/uld/"))
            {
                string name = Path.GetFileNameWithoutExtension(p);
                if (name.EndsWith("_hr1"))
                    name = name[..^4];
                Verify("ui/uld/" + name + ".uld", "ULD name", depth);
                if (p.EndsWith(".tex"))
                    foreach (string theme in new[] { "", "light/", "third/", "fourth/" })
                    foreach (string suffix in new[] { "", "_hr1" })
                        Verify($"ui/uld/{theme}{name}{suffix}.tex", source, depth);
            }
        }
        void Field(string v, string origin)
        {
            string table = origin.Split('.')[0];
            if (v.Contains('/') && v.Contains('.'))
                Add(v, origin);
            switch (table)
            {
                case "ActionTimeline":
                case "CutActionTimeline":
                case "WeaponTimeline":
                case "MotionTimeline":
                    Add("chara/action/" + v + ".tmb", origin);
                    break;
                case "Channeling":
                    Add("vfx/channeling/eff/" + v + ".avfx", origin);
                    break;
                case "Omen":
                    Add("vfx/omen/eff/" + v + ".avfx", origin);
                    break;
                case "BenchmarkCutSceneTable":
                case "Cutscene":
                    Add("cut/" + v + ".cutb", origin);
                    break;
                case "TerritoryType":
                    foreach (var ext in new[] { ".lvb", ".lcb", ".svb", ".envb" })
                        Add("bg/" + v + ext, origin);
                    break;
                case "LoadingImage":
                    Add("ui/loadingimage/" + v + ".tex", origin);
                    Add("ui/loadingimage/" + v + "_hr1.tex", origin);
                    break;
                case "Map":
                    foreach (var ext in new[] { "_m", "_s", "d", "_m_hr1", "_s_hr1", "d_hr1" })
                        Add($"ui/map/{v}/{v.Replace("/", "")}{ext}.tex", origin);
                    break;
                case "Mount":
                case "SEBattle":
                case "Jingle":
                case "AdvancedVibration":
                case "SE":
                    string effect = v.TrimStart('/');
                    foreach (
                        string sub in new[]
                        {
                            "",
                            "battle/etc/",
                            "battle/",
                            "system/",
                            "event/",
                            "battle/pc/",
                        }
                    )
                        Add($"sound/{sub}{effect}" + (effect.EndsWith(".scd") ? "" : ".scd"), origin);
                    break;
            }
        }
        try
        {
            var source = new GameClient(client) { AllowPartialSheets = true };
            using var game =
                definitions == null
                    ? new ARealmReversed(null, Language.None, source)
                    : ARealmReversed.OpenLocal(definitions, Language.None, source);
            Tables.Scan(game, output, Field, token, log, reportProgress);
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
        {
            warnings.WriteLine("Definition lookup unavailable: " + ex.Message);
            try
            {
                using var raw = ARealmReversed.OpenLocal(
                    null,
                    Language.None,
                    new GameClient(client) { AllowPartialSheets = true }
                );
                Tables.Scan(raw, output, Field, token, log, reportProgress);
            }
            catch (Exception error) when (error is not (OutOfMemoryException or OperationCanceledException))
            {
                warnings.WriteLine("EXD unavailable: " + error.Message);
                log("No readable EXD. Scanning resources only.");
            }
        }
        reportProgress?.Invoke(0, 0);
        log($"Table hits {hits.Count}");
        if (args.Length == 3 && installed.Contains("060000"))
            foreach (var pack in packs.InstalledVariants(SC.PackIdentifier.Get("ui/uld/xxx")))
            {
                string[] variants = ["", "hq", "en", "ja", "de", "fr", "chs", "cht", "ko", "tc"];
                foreach (var (_, path) in Imaging.IconHelper.ScanPaths(pack, variants, token))
                    Verify(path, "Icon");
                log($"With icons {hits.Count}");
                if (
                    pack.Source is SC.IndexSource ui
                    && ui.Index.Directories.TryGetValue(SC.Hash.Compute("ui/uld"), out var uld)
                )
                    foreach (var f in uld.Files.Values.Where(f => !f.IsCollision))
                    {
                        try
                        {
                            var file = ui.GetFile(uld.Key, f.FileKey);
                            if (file is SC.FileDefault)
                                inspect.Enqueue(("ui/uld", file, 0));
                        }
                        catch (Exception ex)
                        {
                            warnings.WriteLine(ex.Message);
                        }
                    }
            }
        int count = 0;
        var references = new ResourceReferences();
        var counts = new Dictionary<string, int>();
        void Inspect(SC.File file, string path, string extension, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (!scanned.Add((file.Pack, file.Index.DatFile, file.Index.Offset)))
                return;
            // Some expansion PAPs contain over 20 MiB of animation data.
            int limit = extension == ".pap" ? 64 << 20 : 16 << 20;
            if (file.CommonHeader.UncompressedLength > limit)
            {
                warnings.WriteLine("Large " + path);
                return;
            }
            references.Read(
                extension,
                file.Pack.Id.Expansion,
                file.GetData(),
                (value, origin) => Add(value, origin, depth + 1),
                message => warnings.WriteLine($"{path} {message}"),
                token
            );
            counts[extension] = counts.GetValueOrDefault(extension) + 1;
            count++;
            if (count % 10000 == 0)
                log($"Inspected {count}, queue {inspect.Count}, hits {hits.Count}");
        }

        if (args.Length == 3)
        {
            ScanReferenceFiles(
                packs,
                installed,
                feed,
                seed,
                references,
                (file, path, extension) => Inspect(file, path, extension, 0),
                (value, source) => Add(value, source),
                log,
                warnings,
                token,
                reportProgress
            );
        }

        // Resolving a reference may discover further files. Include the live queue in the total.
        int processed = 0;
        while (inspect.TryDequeue(out var entry))
        {
            token.ThrowIfCancellationRequested();
            if (processed % 256 == 0)
                reportProgress?.Invoke(processed, processed + inspect.Count + 1);
            processed++;
            try
            {
                string type = entry.Path == "ui/uld" ? "ULD" : Path.GetExtension(entry.Path);
                Inspect(entry.File, entry.Path, type, entry.Depth);
            }
            catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
            {
                warnings.WriteLine($"{entry.Path} {ex.Message}");
            }
        }
        if (args.Length == 3)
            log(
                $"Reference files: CUTB {counts.GetValueOrDefault(".cutb")}, AVFX {counts.GetValueOrDefault(".avfx")}, PAP {counts.GetValueOrDefault(".pap")}"
            );
        Directory.CreateDirectory(Path.Combine(output, "proposals"));
        using var report = File.CreateText(Path.Combine(output, "verified.tsv"));
        report.WriteLine("pack\tpath\tevidence\tsource\tnew");
        int total = 0;
        int verified = 0;
        foreach (var g in hits.GroupBy(p => p.Key.Pack).OrderBy(g => g.Key))
        {
            var file = Path.Combine(seed, g.Key + ".txt");
            var known =
                feed != null ? feed.Read(g.Key, token).ToHashSet(StringComparer.Ordinal)
                : File.Exists(file) ? File.ReadLines(file).ToHashSet(StringComparer.Ordinal)
                : [];
            var fresh = new List<Candidate>();
            foreach (var item in g.OrderBy(x => x.Key.Path, StringComparer.Ordinal))
            {
                if (verified++ % 1024 == 0)
                    reportProgress?.Invoke(verified - 1, hits.Count);
                bool novel = !known.Contains(item.Key.Path);
                report.WriteLine(
                    $"{g.Key}\t{item.Key.Path}\t{item.Value.Proof}\t{item.Value.Source}\t{novel}"
                );
                if (novel)
                    fresh.Add(Candidate.Create(g.Key, item.Key.Path, item.Value.Proof));
            }
            total += fresh.Count;
            token.ThrowIfCancellationRequested();
            foreach (var (i, chunk) in fresh.Chunk(1000).Index())
            {
                var proposal = new Proposal(1, chunk);
                proposal.Save(Path.Combine(output, "proposals", $"{g.Key}-{i:D4}.json"));
                collect?.Invoke(proposal);
            }
        }
        reportProgress?.Invoke(0, 0);
        log($"Verified {hits.Count}, new {total}, inspected {count}");
    }

    private static bool IsReferenceFile(string extension) => extension is ".avfx" or ".cutb" or ".pap";

    private static void ScanReferenceFiles(
        SC.PackCollection packs,
        HashSet<string> installed,
        PathFeed? feed,
        string seed,
        ResourceReferences references,
        Action<SC.File, string, string> inspect,
        Action<string, string> emit,
        Action<string> log,
        TextWriter warnings,
        CancellationToken token,
        Action<int, int>? reportProgress
    )
    {
        var local = feed?.ApprovedPaths(token).ToLookup(c => c.Pack, c => c.Path);
        IEnumerable<string> Names(string pack)
        {
            var file = Path.Combine(seed, pack + ".txt");
            var names =
                feed != null ? feed.ScanNames(pack, token)
                : File.Exists(file) ? File.ReadLines(file)
                : [];
            return local == null ? names : names.Concat(local[pack]);
        }

        // These packs contain the studio catalogs. Inspect in archive order so
        // even files whose own names are still unknown can contribute paths.
        foreach (
            var (id, variant) in packs
                .InstalledPacks()
                .Where(p => p.Identifier.Type is "cut" or "chara" or "vfx")
        )
        {
            token.ThrowIfCancellationRequested();
            var archive = packs.GetPack(id, variant);
            log($"Scanning references in {id.Type}/{id.Expansion}");
            var entries = archive.Entries(token).OrderBy(e => e.Dat).ThenBy(e => e.Offset).ToArray();
            for (int index = 0; index < entries.Length; index++)
            {
                if (index % 512 == 0)
                    reportProgress?.Invoke(index, entries.Length);
                var entry = entries[index];
                token.ThrowIfCancellationRequested();
                try
                {
                    var file = archive.OpenEntry(entry.Folder, entry.Key);
                    if (
                        file is SC.FileDefault
                        && AssetFormat.InferExtension(file) is { } extension
                        && IsReferenceFile(extension)
                    )
                        inspect(file, $"{id.Type}/{id.Expansion}/{entry.Key:x8}{extension}", extension);
                }
                catch (Exception error)
                    when (error is not (OutOfMemoryException or OperationCanceledException))
                {
                    warnings.WriteLine($"{id.Type}/{id.Expansion}/{entry.Key:x8} {error.Message}");
                }
            }
        }

        // Use the catalogs for mixed packs rather than probing every terrain
        // texture and model. Include locally approved paths in the same pass.
        int packsRead = 0;
        foreach (var pack in installed)
        {
            reportProgress?.Invoke(packsRead++, installed.Count);
            if (
                pack.StartsWith("04", StringComparison.Ordinal)
                || pack.StartsWith("08", StringComparison.Ordinal)
            )
                continue;
            foreach (var path in Names(pack))
            {
                token.ThrowIfCancellationRequested();
                if (pack.StartsWith("03", StringComparison.Ordinal))
                {
                    references.KnownVoice(path, emit);
                    continue;
                }
                var extension = Path.GetExtension(path);
                if (!IsReferenceFile(extension))
                    continue;
                try
                {
                    if (packs.TryGetFile(path, out var file))
                        inspect(file, path, extension);
                }
                catch (Exception error)
                    when (error is not (OutOfMemoryException or OperationCanceledException))
                {
                    warnings.WriteLine($"{path} {error.Message}");
                }
            }
        }
    }
}
