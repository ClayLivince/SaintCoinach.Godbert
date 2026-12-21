namespace Godbert.Data;

readonly record struct CellPoint(int Row, int Column);

sealed record CellArea(CellPoint Start, CellPoint End)
{
    public int Left => Math.Min(Start.Column, End.Column);
    public int Right => Math.Max(Start.Column, End.Column);
    public int Top => Math.Min(Start.Row, End.Row);
    public int Bottom => Math.Max(Start.Row, End.Row);

    public bool Contains(CellPoint p) =>
        p.Row >= Top && p.Row <= Bottom && p.Column >= Left && p.Column <= Right;
}
