using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SaintCoinach.Schema.Conversion;
using SaintCoinach.Schema.Formats.ExdSchema;
using SaintCoinach.Schema.Layout;
using SaintCoinach.Schema.Model;

namespace SaintCoinach.Schema.Editing;

public sealed record ExdUpdate(
    string Sheet,
    string Base,
    string Revision,
    FlatSheet? Previous,
    FlatSheet? Incoming,
    string? Warning,
    IReadOnlyList<string> Changes
)
{
    public override string ToString() => $"{Sheet} ({(Warning != null ? "!" : Changes.Count.ToString())})";

    public string? Import(SheetVersion version, bool keepLocal)
    {
        if (Incoming == null || Warning != null || (version.ExdRevision ?? ExdUpdates.Initial) != Base)
            return "Cannot import this update. Check the layout and refresh.";
        const string source = "exdschema";
        // Keep manual column alignments on columns that upstream did not rename.
        var names = Incoming.Fields.ToDictionary();
        if (version.AliasSources.Contains(source) && Previous != null)
        {
            var current = DefinitionResolver.AliasFlat(Sheet, version, source);
            foreach (var (column, field) in Incoming.Fields)
                if (Previous[column]?.Name == field.Name)
                    names[column] = field with { Name = current[column]?.Name };
        }
        else if (!version.AliasSources.Contains(source))
            version.AliasSources.Add(source);
        foreach (var field in version.Fields)
            field.Aliases.Remove(source);
        DefinitionBuilder.AddAliases(
            version,
            source,
            new FlatSheet
            {
                Sheet = Sheet,
                Source = source,
                Fields = names,
                DefinedColumnCount = Incoming.DefinedColumnCount,
            }
        );
        foreach (var (column, field) in Incoming.Fields)
        {
            if (Previous?[column]?.Name == field.Name)
                continue;
            version.Reviewed.GetValueOrDefault(source)?.Remove(column);
            version.Unknown.GetValueOrDefault(source)?.Remove(column);
            if (keepLocal)
                DefinitionEdits.MarkReviewed(version, source, [column], _ => field.Name);
        }
        version.ExdRevision = Revision;
        return null;
    }
}

public static class ExdUpdates
{
    // The original v2 import used the latest branch at this revision.
    public const string Initial = "a1e24a0c72058353f30f23beb996792cdb926868";

    public static ExdUpdate? Compare(
        SheetLayout layout,
        string baseline,
        string revision,
        SchemaSheet? before,
        SchemaSheet? after
    )
    {
        var changes = new List<string>();
        var old = before == null ? null : ExdSchemaReader.ToFlat(before, layout, "exdschema");
        var next = after == null ? null : ExdSchemaReader.ToFlat(after, layout, "exdschema");
        string? warning =
            next == null ? "Sheet removed upstream."
            : after!.Name != layout.Name || (before != null && before.Name != layout.Name)
                ? "Sheet identity changed."
            : next.Warnings.FirstOrDefault() ?? old?.Warnings.FirstOrDefault();
        if (warning == null)
        {
            void Diff(string key, string? a, string? b)
            {
                if (a != b)
                    changes.Add($"{key}: {a ?? "—"} → {b ?? "—"}");
            }
            Diff("Display", old?.DefaultColumn, next!.DefaultColumn);
            Diff(
                "Relations",
                JsonSerializer.Serialize(before?.Relations),
                JsonSerializer.Serialize(after!.Relations)
            );
            foreach (var (col, f) in next.Fields.OrderBy(p => p.Key))
            {
                var prev = old?[col];
                Diff($"#{col} name", prev?.Name, f.Name);
                Diff($"#{col} converter", prev?.Converter.ToString() ?? "", f.Converter.ToString());
                Diff($"#{col} comment", prev?.Comment, f.Comment);
            }
            static string Shape(List<SchemaField> fields) =>
                string.Join(
                    ",",
                    fields.Select(f => f.Type == "array" ? $"{f.Count}[{Shape(f.Fields ?? [])}]" : ".")
                );
            if (before != null && Shape(before.Fields) != Shape(after.Fields))
                changes.Add("Array layout changed. Verify column alignment before reviewing names.");
            if (changes.Count == 0 && JsonSerializer.Serialize(before) == JsonSerializer.Serialize(after))
                return null;
            if (changes.Count == 0)
                changes.Add("Upstream grouping or metadata changed.");
        }
        return new(layout.Name, baseline, revision, old, next, warning, changes);
    }

    public static async Task<(string Status, List<ExdUpdate> Updates)> Check(
        string path,
        IReadOnlyList<(SheetLayout Layout, string Base)> sheets,
        bool fetch = true
    )
    {
        async Task<string> Git(params string[] args)
        {
            var info = new ProcessStartInfo("git")
            {
                WorkingDirectory = path,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            info.Environment["GIT_TERMINAL_PROMPT"] = "0";
            foreach (var arg in args)
                info.ArgumentList.Add(arg);
            using var p = Process.Start(info)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            try
            {
                await p.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                p.Kill(true);
                throw new IOException("Git timed out.");
            }
            if (p.ExitCode != 0)
                throw new IOException((await stderr).Trim());
            return await stdout;
        }

        const string tip = "refs/remotes/origin/latest";
        if ((await Git("rev-parse", "--show-prefix")).Trim().Length != 0)
            throw new IOException("Choose the root of the EXDSchema repository.");
        var status = "Cached";
        if (fetch)
        {
            try
            {
                await Git(
                    "fetch",
                    "--no-tags",
                    "--no-recurse-submodules",
                    "origin",
                    "+refs/heads/latest:" + tip
                );
                status = "Fetched";
            }
            catch (IOException e)
            {
                status = "Offline / cached: " + e.Message.Split('\n')[0];
            }
        }
        string revision;
        try
        {
            revision = (await Git("rev-parse", "--verify", tip)).Trim();
        }
        catch (IOException)
        {
            revision = (await Git("rev-parse", "--verify", "refs/heads/latest")).Trim();
        }
        // Keep reviewed revisions reachable even if upstream rewrites latest.
        if (status == "Fetched")
        {
            await Git("update-ref", "refs/scschema/" + revision, revision);
        }
        var updates = new List<ExdUpdate>();
        foreach (var group in sheets.GroupBy(s => s.Base))
        {
            if (group.Key == revision)
                continue;
            if (!Regex.IsMatch(group.Key, "^[0-9a-f]{40}$"))
                throw new InvalidDataException("Invalid EXD revision.");
            var diff = await Git(
                "diff",
                "--no-ext-diff",
                "--no-renames",
                "--name-status",
                group.Key,
                revision,
                "--",
                "*.yml"
            );
            var files = diff.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.TrimEnd().Split('\t'))
                .ToDictionary(parts => parts[1], parts => parts[0]);
            foreach (var (layout, baseline) in group)
            {
                var file = layout.Name + ".yml";
                if (!files.TryGetValue(file, out var kind))
                    continue;
                var before =
                    kind == "A" ? null : ExdSchemaReader.Parse(await Git("show", baseline + ":" + file));
                var after =
                    kind == "D" ? null : ExdSchemaReader.Parse(await Git("show", revision + ":" + file));
                if (Compare(layout, baseline, revision, before, after) is { } update)
                    updates.Add(update);
            }
        }
        return ($"{updates.Count} sheet(s) · {revision[..8]} · {status}", updates);
    }
}
