using SaintCoinach.Schema.Conversion;
using SaintCoinach.Schema.Formats.V2;
using SaintCoinach.Schema.Layout;
using SaintCoinach.Schema.Model;

namespace SaintCoinach.Schema.Editing;

/// <summary>
/// Editing state over a <see cref="Workspace"/>: per-sheet undo/redo (whole-sheet JSON snapshots),
/// which sheets have unsaved changes, and saving them back to the definitions folder.
/// </summary>
public sealed class EditSession
{
    private const int MaxUndo = 200;
    private readonly Dictionary<string, List<string>> _undo = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _redo = new(StringComparer.Ordinal);
    private readonly HashSet<string> _dirty = new(StringComparer.Ordinal);

    // JSON as it is on disk ("" = no file), recorded when a sheet is first edited or saved
    private readonly Dictionary<string, string> _saved = new(StringComparer.Ordinal);

    public EditSession(Workspace workspace) => Workspace = workspace;

    public Workspace Workspace { get; }

    public IReadOnlyCollection<string> DirtySheets => _dirty;

    public bool IsDirty(string sheet) => _dirty.Contains(sheet);

    public bool CanUndo(string sheet) => _undo.TryGetValue(sheet, out var s) && s.Count > 0;

    public bool CanRedo(string sheet) => _redo.TryGetValue(sheet, out var s) && s.Count > 0;

    /// <summary>
    /// Runs an edit on the version for the client's layout of <paramref name="sheet"/>, creating the
    /// definition file and version if there are none yet. Returns the edit's error, if any; a
    /// failed edit leaves nothing to undo. With <paramref name="keepAliases"/> the edit's own
    /// aliases stay as they are (an edit that fills in a whole version, such as a migration);
    /// otherwise aliases are re-attached to the columns they were on.
    /// </summary>
    public string? Apply(string sheet, Func<SheetVersion, string?> edit, bool keepAliases = false)
    {
        var layout = Workspace.Layouts.Sheets[sheet];
        var existed = Workspace.Definitions.TryGetValue(sheet, out var definition);
        definition ??= new SheetDefinition { Sheet = sheet };
        var before = existed ? DefinitionJson.ToJson(definition) : null;
        _saved.TryAdd(sheet, before ?? "");
        var version = definition.FindVersion(layout.Fingerprint);
        var createdVersion = version == null;
        if (version == null)
        {
            version = new SheetVersion { Fingerprints = [layout.Fingerprint] };
            definition.Versions.Add(version);
        }

        // Aliases record what other sources call *columns*. Remember them by column, run the
        // edit, then hang them back on whatever fields cover those columns now: a renamed field
        // keeps its upstream name, a moved field does not drag the old columns' names along.
        var aliasesByColumn = version.AliasSources.ToDictionary(
            s => s,
            s => DefinitionResolver.AliasFlat(sheet, version, s)
        );

        string? error;
        try
        {
            // a whole-version edit (migration) sets its own default column
            error = keepAliases ? edit(version) : DefinitionEdits.KeepReferences(version, edit);
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            error = e.Message;
        }
        if (error != null)
        {
            // An edit that changed things before failing must not leave them half done.
            if (before != null)
                Workspace.Definitions[sheet] = DefinitionJson.Parse(before);
            else if (createdVersion)
                definition.Versions.Remove(version);
            return error;
        }
        if (!keepAliases)
        {
            foreach (var f in version.Fields)
                f.Aliases.Clear();
            version.ColumnAliases.Clear();
            foreach (var (source, flat) in aliasesByColumn)
                DefinitionBuilder.AddAliases(version, source, flat);
        }
        if (!existed)
            Workspace.Definitions[sheet] = definition;
        Push(_undo, sheet, before ?? "");
        Stack(_redo, sheet).Clear();
        UpdateDirty(sheet);
        Workspace.InvalidateSheet(sheet);
        return null;
    }

    public bool Undo(string sheet) => Step(sheet, _undo, _redo);

    public bool Redo(string sheet) => Step(sheet, _redo, _undo);

    private bool Step(
        string sheet,
        Dictionary<string, List<string>> from,
        Dictionary<string, List<string>> to
    )
    {
        var stack = Stack(from, sheet);
        if (stack.Count == 0)
            return false;
        var snapshot = stack[^1];
        stack.RemoveAt(stack.Count - 1);
        Push(
            to,
            sheet,
            Workspace.Definitions.TryGetValue(sheet, out var current) ? DefinitionJson.ToJson(current) : ""
        );
        if (snapshot.Length == 0)
            Workspace.Definitions.Remove(sheet);
        else
            Workspace.Definitions[sheet] = DefinitionJson.Parse(snapshot);
        UpdateDirty(sheet);
        Workspace.InvalidateSheet(sheet);
        return true;
    }

    /// <summary>
    /// Problems that block saving: overlapping or out-of-range columns, duplicate names. Other
    /// issues (such as a link on a bool column) are reported but do not stop a save.
    /// </summary>
    public IReadOnlyList<string> BlockingIssues(string sheet)
    {
        var analysis = Workspace.Analyze(sheet);
        return analysis.Issues.Where(i => i.Blocking).Select(i => i.Message).ToList();
    }

    /// <summary>Writes one sheet. Returns an error instead of saving if it has blocking issues.</summary>
    public string? Save(string sheet)
    {
        var blocking = BlockingIssues(sheet);
        if (blocking.Count > 0)
            return $"{sheet} not saved: {blocking[0]}";
        try
        {
            WriteSheet(sheet);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"{sheet} save failed: {e.Message}";
        }
        Workspace.InvalidateSheet(sheet);
        _dirty.Remove(sheet);
        _saved[sheet] = CurrentJson(sheet);
        return null;
    }

    private void WriteSheet(string sheet)
    {
        Directory.CreateDirectory(Workspace.DefinitionsDirectory);
        var path = Path.Combine(
            Workspace.DefinitionsDirectory,
            LayoutSnapshot.SheetFileStem(sheet) + DefinitionJson.Extension
        );
        if (
            Workspace.Warnings.Any(w =>
                w.StartsWith(Path.GetFileName(path) + ":", StringComparison.OrdinalIgnoreCase)
            )
        )
            throw new IOException("Cannot overwrite an unreadable definition. Repair the source file first.");
        if (Workspace.Definitions.TryGetValue(sheet, out var definition))
        {
            DefinitionJson.WriteFile(path, definition);
            LayoutSnapshot.Write(
                Path.Combine(Workspace.DefinitionsDirectory, "layouts"),
                Workspace.Layouts.Sheets[sheet]
            );
        }
        else if (File.Exists(path))
            File.Delete(path); // undone back to "no file"
    }

    private string CurrentJson(string sheet) =>
        Workspace.Definitions.TryGetValue(sheet, out var d) ? DefinitionJson.ToJson(d) : "";

    /// <summary>A sheet is dirty when it differs from what is on disk, so undoing back to it clears the mark.</summary>
    private void UpdateDirty(string sheet)
    {
        if (_saved.TryGetValue(sheet, out var saved) && saved == CurrentJson(sheet))
            _dirty.Remove(sheet);
        else
            _dirty.Add(sheet);
    }

    /// <summary>Saves every changed sheet; returns the errors of those that could not be saved.</summary>
    public List<string> SaveAll() => _dirty.ToList().Select(Save).OfType<string>().ToList();

    private static List<string> Stack(Dictionary<string, List<string>> d, string sheet)
    {
        if (!d.TryGetValue(sheet, out var s))
            d[sheet] = s = [];
        return s;
    }

    private static void Push(Dictionary<string, List<string>> d, string sheet, string snapshot)
    {
        var s = Stack(d, sheet);
        s.Add(snapshot);
        if (s.Count > MaxUndo)
            s.RemoveAt(0);
    }
}
