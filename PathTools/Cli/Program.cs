using System.Security.Cryptography;
using SaintCoinach.Paths;

try
{
    switch (args)
    {
        case ["keys", var priv, var pub]:
            using (var key = ECDsa.Create(ECCurve.NamedCurves.nistP256))
            {
                if (File.Exists(priv) || File.Exists(pub))
                    throw new IOException("Key already exists");
                File.WriteAllText(priv, key.ExportPkcs8PrivateKeyPem());
                File.WriteAllText(pub, key.ExportSubjectPublicKeyInfoPem());
            }
            break;
        case ["publish", var seed, var approved, var output, var keyFile, var sequence, var revision]:
            Publisher.Publish(seed, approved, output, keyFile, long.Parse(sequence), revision);
            break;
        case ["update", var location, var pub, var cache]:
            var result = await new PathFeed(
                location.StartsWith("https://") ? location : Path.GetFullPath(location),
                File.ReadAllText(pub),
                cache
            ).Update();
            Console.WriteLine($"Installed {result.Sequence}: {result.Shards.Sum(s => s.Count)} paths");
            break;
        case ["rollback", var pub, var cache]:
            Console.WriteLine(new PathFeed("", File.ReadAllText(pub), cache).Rollback().Sequence);
            break;
        case ["stage", var root, var file]:
            Console.WriteLine(Review.Stage(root, File.ReadAllBytes(file)));
            break;
        case ["decide", var root, var id, var decision, var reason] when decision is "approve" or "reject":
            Review.Decide(root, id, decision == "approve", reason);
            break;
        case ["submit", var repo, var file]:
            Console.WriteLine(await Review.Submit(repo, File.ReadAllBytes(file), default));
            break;
        case ["id", var file]:
            Console.WriteLine(Review.Id(File.ReadAllBytes(file)));
            break;
        case ["audit", var queue]:
            HashSet<(string, string)> unique = [];
            int batches = 0;
            foreach (var f in Directory.EnumerateFiles(queue, "*.json"))
            {
                var raw = File.ReadAllBytes(f);
                if (Review.Id(raw) != Path.GetFileNameWithoutExtension(f))
                    throw new InvalidDataException("Bad proposal ID: " + f);
                foreach (var c in Proposal.Parse(raw).Paths)
                    if (!unique.Add((c.Pack, c.Path)))
                        throw new InvalidDataException("Duplicate: " + c.Path);
                batches++;
            }
            Console.WriteLine($"{batches} batches, {unique.Count} paths");
            break;
        case ["validate", var file]:
            Console.WriteLine(Proposal.Parse(File.ReadAllBytes(file)).Paths.Length + " verified hashes");
            break;
        default:
            throw new ArgumentException(
                "keys PRIVATE PUBLIC | publish SEED APPROVED OUTPUT PRIVATE VERSION REVISION | update FEED PUBLIC CACHE | rollback PUBLIC CACHE | validate FILE"
            );
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
return 0;
