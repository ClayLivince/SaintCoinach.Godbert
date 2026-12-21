namespace Godbert.Versions;

sealed record VersionInfo(
    string Label,
    string Client,
    string Build,
    string Stamp,
    string Language,
    DateTime Captured,
    bool Partial,
    bool TablesOnly,
    long Count,
    string Installation = ""
)
{
    public override string ToString() =>
        $"{Label} · {Client} · {Captured.ToLocalTime():yy-MM-dd HH:mm}"
        + (
            Partial ? UiText.Versions_Partial
            : TablesOnly ? UiText.Versions_EXD
            : ""
        );
}

sealed record Snapshot(string File, VersionInfo Info)
{
    public bool Shared => Info.Stamp.StartsWith("shared-", StringComparison.Ordinal);

    public override string ToString() => Info.ToString();
}

sealed record Coverage(string Kind, string Scope, long Count, string Warning)
{
    public override string ToString() =>
        $"{(Scope == "" ? UiText.Versions_AllGroups : Scope)}  ·  {Count:N0}"
        + (Warning.Length == 0 ? "" : "  ⚠");
}
