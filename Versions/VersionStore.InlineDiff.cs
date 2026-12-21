using Godbert.Studio;

namespace Godbert.Versions;

static partial class VersionStore
{
    internal static HashSet<string> ReadIds(
        Snapshot source,
        string kind,
        string scope,
        CancellationToken ct,
        out bool incomplete
    )
    {
        using var db = Open(source.File);
        using var group = CreateCommand(
            db,
            "SELECT warning FROM coverage WHERE kind=$p0 AND scope=$p1",
            kind,
            scope
        );
        incomplete = group.ExecuteScalar() is string warning && warning != "";
        using var query = CreateCommand(db, "SELECT id FROM items WHERE kind=$p0 AND scope=$p1", kind, scope);
        using var reader = query.ExecuteReader();
        var result = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            result.Add(reader.GetString(0));
        }
        return result;
    }

    internal static string StudioCompareKey(Snapshot baseline, Subject item)
    {
        var id = VersionKey.StudioId(item);
        return baseline.Shared ? PathKey(id) : id;
    }
}
