using Godbert.Workspace;

namespace Godbert.Explorer;

sealed record PackInfo(int Id, string Name, bool DVariant = false)
{
    public override string ToString() => Name;

    public SC.PackIdentifier Identifier => new((byte)(Id >> 16), (byte)(Id >> 8), (byte)Id);

    public static IEnumerable<PackInfo> Find(Session s)
    {
        foreach (var (key, variant) in s.Packs.InstalledPacks())
        {
            int id = (key.TypeKey << 16) | (key.ExpansionKey << 8) | key.Number;
            yield return new(id, $"{key.Type} · {key.Expansion} · {id:x6}" + (variant ? ".d" : ""), variant);
        }
    }
}
