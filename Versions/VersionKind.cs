namespace Godbert.Versions;

// These identifiers are shared with persisted inventories and SQLite queries.
static class VersionKind
{
    public const string Sheets = "Sheets";
    public const string Rows = "Rows";
    public const string Studio = "Studio";
    public const string Icons = "Icons";
    public const string IconSets = "Icon sets";
    public const string Maps = "Maps";
    public const string Sounds = "Sounds";
    public const string Files = "Files";

    public static readonly string[] All = [Sheets, Rows, Studio, Icons, IconSets, Maps, Sounds, Files];

    public static string DisplayName(string kind) =>
        kind switch
        {
            Sheets => UiText.Versions_Sheets,
            Rows => UiText.Versions_Rows,
            Studio => UiText.Versions_StudioCategory,
            Icons => UiText.Common_Icons,
            IconSets => UiText.Versions_IconSets,
            Maps => UiText.Common_Maps,
            Sounds => UiText.Sounds_Title,
            Files => UiText.Versions_Files,
            _ => kind,
        };
}
