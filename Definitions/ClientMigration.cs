using Godbert.Workspace;
using SaintCoinach.Schema.Formats.V2;
using SaintCoinach.Schema.GameData;
using SaintCoinach.Schema.Layout;
using SaintCoinach.Schema.Migration;
using SaintCoinach.Schema.Model;

namespace Godbert.Definitions;

internal sealed record ClientMigration(string Folder, int Migrated, int Pending, int NewSheets)
{
    public static ClientMigration Create(
        string client,
        string source,
        string oldPath,
        ExcelLanguage language,
        CancellationToken token,
        IProgress<string> progress
    )
    {
        var parent = Path.Combine(Settings.Folder, "Migrations");
        Directory.CreateDirectory(parent);
        var folder = Path.Combine(
            parent,
            $"{Path.GetFileName(client)}-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"
        );
        var staging = folder + ".partial";
        Directory.CreateDirectory(staging);
        try
        {
            foreach (var sub in new[] { "", "layouts", "config" })
            {
                var from = Path.Combine(source, sub);
                if (!Directory.Exists(from))
                    continue;
                var to = Path.Combine(staging, sub);
                Directory.CreateDirectory(to);
                foreach (var file in Directory.EnumerateFiles(from, "*.json"))
                {
                    token.ThrowIfCancellationRequested();
                    File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
                }
            }
            int migrated = 0,
                pending = 0,
                added = 0;
            var report = new List<string> { "Sheet\tResult\tEXH\tDetails" };
            using var ws = SaintCoinach.Schema.Editing.Workspace.Open(client, staging, clientView: true);
            GameExcel? OpenPrevious()
            {
                if (!Directory.Exists(oldPath))
                    return null;
                try
                {
                    return new GameExcel(oldPath);
                }
                catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
                {
                    Settings.Log(string.Format(UiText.Definitions_CannotSamplePreviousClient, e.Message));
                    return null;
                }
            }
            using var previous = OpenPrevious();
            var samples = File.Exists(oldPath) ? DataSample.ReadFile(oldPath).Samples : null;
            var layouts = Path.Combine(staging, "layouts");
            foreach (var (name, layout) in ws.Layouts.Sheets)
            {
                token.ThrowIfCancellationRequested();
                void Record(string state, string details) =>
                    report.Add(
                        $"{name}\t{state}\t{layout.Fingerprint}\t{details.ReplaceLineEndings(" ").Replace('\t', ' ')}"
                    );
                try
                {
                    if (!ws.Definitions.TryGetValue(name, out var definition))
                    {
                        added++;
                        Record("New", "Raw columns");
                        continue;
                    }
                    if (definition.FindVersion(layout.Fingerprint) != null)
                    {
                        var check = DefinitionCheck.Inspect(staging, layout, definition);
                        if (!check.Compatible)
                            pending++;
                        Record(check.Status.ToString(), check.Difference?.Summary ?? "");
                        continue;
                    }
                    progress.Report(string.Format(UiText.Definitions_Migrating, name));
                    DataSample? old = samples?.GetValueOrDefault(name);
                    if (
                        previous != null
                        && previous.AllSheetNames.Contains(name)
                        && previous.GetHeader(name) is { } h
                    )
                    {
                        var baseline = SheetLayout.FromHeader(h);
                        if (definition.FindVersion(baseline.Fingerprint) != null)
                        {
                            LayoutSnapshot.Write(layouts, baseline);
                            old = DataSample.FromGame(previous, name, language);
                        }
                    }
                    var result =
                        VersionMigrator.MigrateSheet(
                            definition,
                            layouts,
                            layout,
                            old == null ? null : new Dictionary<uint, DataSample> { [old.Fingerprint] = old },
                            sample => DataSample.FromGame(ws.Excel, name, sample.Language, sample.Keys)
                        ) ?? throw new InvalidDataException(UiText.Definitions_MigrationBaselineRequired);
                    if (result.Version.Fields.Count == 0 && definition.Versions.Any(v => v.Fields.Count > 0))
                        throw new InvalidDataException(UiText.Definitions_NoFieldsCouldBeAligned);
                    var issues = DefinitionResolver.ValidateDetailed(name, result.Version, layout);
                    if (issues.Count > 0)
                        throw new InvalidDataException(issues[0].Message);
                    string note = string.Format(
                        UiText.Definitions_MigrationSummary,
                        result.FromFingerprint,
                        result.Mapping.RowsCompared,
                        result.FieldsKept,
                        result.FieldsRemoved
                    );
                    result.Version.Review.Insert(0, note);
                    definition.Versions.Add(result.Version);
                    LayoutSnapshot.Write(layouts, layout);
                    if (!DefinitionCheck.Inspect(staging, layout, definition).Compatible)
                        throw new InvalidDataException("Incompatible snapshot");
                    var file = Path.Combine(staging, LayoutSnapshot.SheetFileStem(name) + ".json");
                    DefinitionJson.WriteFile(file + ".tmp", definition);
                    File.Move(file + ".tmp", file, true);
                    migrated++;
                    Record("Review", note);
                }
                catch (Exception ex)
                    when (ex
                            is not (
                                OutOfMemoryException
                                or OperationCanceledException
                                or UnauthorizedAccessException
                                or IOException
                            )
                    )
                {
                    pending++;
                    Record("Skipped", ex.Message);
                }
            }
            token.ThrowIfCancellationRequested();
            File.WriteAllLines(Path.Combine(staging, "migration.tsv"), report);
            Directory.Move(staging, folder);
            return new(folder, migrated, pending, added);
        }
        finally
        {
            if (Directory.Exists(staging))
                Directory.Delete(staging, true);
        }
    }
}
