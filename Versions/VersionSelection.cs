namespace Godbert.Versions;

sealed record VersionSelection(string Kind, string Scope, HashSet<string> Keys, string Description)
{
    public bool Matches(string kind, string scope, string id) =>
        Kind != kind || Scope != scope || Keys.Contains(id);
}
