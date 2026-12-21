using Godbert.Explorer;
using Godbert.Studio;

namespace Godbert.Versions;

sealed record VersionKey(string Kind, string Scope, string Id, string Caption = "")
{
    public override string ToString() => $"{Scope}    {Id}    {Caption}".Trim();

    public static string StudioId(Subject s) =>
        s.Model is StudioSource { Kind: "file" } f ? f.Value.ToLowerInvariant() : s.Sheet + ":" + s.Id;

    public static string Pack(PackInfo info) => info.Id.ToString("x6") + (info.DVariant ? ".d" : "");

    public static string AssetId(Asset file, Dictionary<(byte, long), uint> full) =>
        file.Folder == null ? file.Key.ToString("x8")
        : full.TryGetValue((file.Dat, file.Offset), out var hash) ? hash.ToString("x8")
        : $"{file.Folder:x8}/{file.Key:x8}";
}
