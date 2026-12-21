using System.Security.Cryptography;
using System.Text;
using Godbert.Workspace;
using SaintCoinach.Paths;

namespace Godbert.Reviews;

sealed class ObservedPaths
{
    readonly SaintCoinach.IO.PackCollection packs;
    readonly string folder;
    readonly object gate = new();

    public ObservedPaths(SaintCoinach.IO.PackCollection packs, string client)
    {
        this.packs = packs;
        folder = SnapshotFolder(client);
        packs.EnablePathDiscovery();
    }

    internal static string SnapshotFolder(string client)
    {
        var key = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(client).ToUpperInvariant()));
        return Path.Combine(Settings.Folder, "observed", Convert.ToHexString(key));
    }

    // Each window writes its own snapshot. Only remove snapshots after a successful review.
    public void Flush()
    {
        lock (gate)
        {
            var paths = packs.DrainObservedPaths();
            if (paths.Length == 0)
                return;
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, Guid.NewGuid().ToString("N"));
            try
            {
                File.WriteAllLines(file, paths);
                File.Move(file, file + ".txt");
            }
            finally
            {
                File.Delete(file);
            }
        }
    }

    public ScanResult Review(
        string game,
        string root,
        PathFeed feed,
        Action<string> log,
        CancellationToken token
    )
    {
        Flush();
        return ReviewSaved(game, root, feed, log, token);
    }

    static readonly object reviewGate = new();

    internal static ScanResult ReviewSaved(
        string game,
        string root,
        PathFeed feed,
        Action<string> log,
        CancellationToken token
    )
    {
        lock (reviewGate)
        {
            token.ThrowIfCancellationRequested();
            var folder = SnapshotFolder(game);
            if (!Directory.Exists(folder))
                return new(0, 0);
            var files = Directory
                .EnumerateFiles(folder, "*.txt")
                .Where(file => Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _))
                .Order()
                .Take(32)
                .ToArray();
            if (files.Length == 0)
                return new(0, 0);
            var result = PathImport.Import(
                game,
                root,
                feed,
                files.SelectMany(f => PathImport.Lines(f, false, token)),
                log,
                token
            );
            foreach (var file in files)
                File.Delete(file);
            return result;
        }
    }
}
