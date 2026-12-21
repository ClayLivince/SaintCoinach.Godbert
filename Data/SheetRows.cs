namespace Godbert.Data;

readonly record struct RowKey(int Row, int? Sub)
{
    public override string ToString() => Sub == null ? Row.ToString() : $"{Row}.{Sub}";
}

sealed record Field(
    int Column,
    string Name,
    int Offset,
    string Type,
    bool IsIcon = false,
    bool ReserveIcon = false
);

sealed record Cell(
    string Text,
    string Raw,
    string? Target = null,
    int? Id = null,
    IconReference? Icon = null,
    int? Badge = null,
    bool Failed = false
);

sealed record GridRow(RowKey Key, int Index);
