namespace Godbert.Data;

sealed record TableLayout(
    int[] Hidden,
    string[] Folded,
    Dictionary<int, double> Widths,
    int? FrozenThrough = null,
    int[]? Pinned = null
);

sealed record TableViewState(
    string Query,
    bool Raw,
    bool Sorted,
    bool Offsets,
    int Selected,
    int Current,
    int RowCount,
    int ColumnCount,
    double X,
    double Y,
    CellArea? Area,
    string Value
);
