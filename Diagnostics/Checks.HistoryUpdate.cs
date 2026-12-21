using Godbert.Desktop;
using Godbert.Versions;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    void CheckHistoryUpdate()
    {
        var test = Directory.CreateTempSubdirectory("GodbertHistory-");
        try
        {
            var install = Path.Combine(test.FullName, "client");
            var pack = Path.Combine(install, "game", "sqpack", "ffxiv");
            Directory.CreateDirectory(pack);
            var config = new Settings
            {
                Root = install,
                VersionDirectory = Path.Combine(test.FullName, "versions"),
            };
            void Patch(string source)
            {
                foreach (var file in Directory.GetFiles(pack, "0a0000.win32.*"))
                    File.Delete(file);
                foreach (
                    var file in Directory.GetFiles(
                        Path.Combine(source, "game", "sqpack", "ffxiv"),
                        "0a0000.win32.*"
                    )
                )
                    File.Copy(file, Path.Combine(pack, Path.GetFileName(file)));
            }
            Patch(root);
            using (var first = new Session(install, "", Language.English))
            {
                Log("Languages: " + string.Join(", ", first.Game.Languages));
                var other = first.Game.Languages.First(l => l != first.Language);
                var saved = VersionStore.Capture(
                    first,
                    config,
                    "Before",
                    config.VersionDirectory,
                    Log,
                    token
                );
                var translated = saved with { Info = saved.Info with { Language = other.ToString() } };
                Require(
                    VersionStore.Encode(saved, token).SequenceEqual(VersionStore.Encode(translated, token)),
                    "Language changed shared inventory"
                );
                // Reproduce the original language-dependent fingerprint.
                var signature = new System.Text.StringBuilder(saved.Info.Build)
                    .Append('|')
                    .Append(first.Language);
                foreach (var f in first.Packs.IndexFiles().OrderBy(x => x.FullName, StringComparer.Ordinal))
                    signature
                        .Append('|')
                        .Append(Path.GetRelativePath(first.Packs.DataDirectory.FullName, f.FullName))
                        .Append(':')
                        .Append(f.Length)
                        .Append(':')
                        .Append(f.LastWriteTimeUtc.Ticks);
                var json = System.Text.Json.JsonSerializer.SerializeToNode(saved.Info)!.AsObject();
                json.Remove("Installation");
                json["Stamp"] = Convert.ToHexString(
                    System.Security.Cryptography.SHA256.HashData(
                        System.Text.Encoding.UTF8.GetBytes(signature.ToString())
                    )
                );
                var legacyPath = Directory.CreateDirectory(Path.Combine(test.FullName, "legacy")).FullName;
                using (
                    var db = new Microsoft.Data.Sqlite.SqliteConnection(
                        new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                        {
                            DataSource = Path.Combine(legacyPath, "old.gbversion"),
                            Pooling = false,
                        }.ToString()
                    )
                )
                {
                    db.Open();
                    using var cmd = db.CreateCommand();
                    cmd.CommandText =
                        "CREATE TABLE metadata(format INTEGER,value TEXT); INSERT INTO metadata VALUES(1,$json)";
                    cmd.Parameters.AddWithValue("$json", json.ToJsonString());
                    cmd.ExecuteNonQuery();
                }
                using var switched = new Session(install, "", other);
                var legacy = VersionStore.Read(legacyPath, switched).Single().Info;
                Require(
                    legacy.Stamp == saved.Info.Stamp && VersionStore.SameClient(legacy, saved.Info),
                    "Legacy language fingerprint"
                );
                Log("Legacy snapshot recognized and shared inventories identical");
                config.Language = other;
                Require(!Shell.CaptureMissing(config, token), "Language switch created a duplicate");
                Log($"Same version across {first.Language} and {other}");
            }
            Patch(Environment.GetCommandLineArgs().Last());
            Require(Shell.CaptureMissing(config, token), "Updated installation skipped");
            using var current = new Session(install, "", config.Language);
            var history = VersionStore.Read(config.VersionDirectory, current);
            Require(
                history.Length == 2 && history[0].Info.Stamp == VersionStore.Stamp(current),
                "Snapshot retention"
            );
            var old = history[1];
            var unrelated = old with
            {
                Info = old.Info with { Installation = "another", Language = history[0].Info.Language },
            };
            Require(
                VersionStore.Previous(
                    [unrelated, old],
                    VersionStore.Installation(current),
                    "client",
                    history[0].Info.Captured
                ) == old,
                "Baseline choice"
            );
            var added = VersionStore.Counts(history[0], old, "Rows", token).Values.Sum();
            var removed = VersionStore.Counts(old, history[0], "Rows", token).Values.Sum();
            Require(added + removed > 0, "Expected distinct test builds");
            Require(VersionStore.ReadLayout(old, "Item") != null, "Missing old layout");
            Log($"Same installation: +{added} -{removed} rows, original layout retained");
            Log("DONE");
        }
        finally
        {
            test.Delete(true);
        }
    }
}
