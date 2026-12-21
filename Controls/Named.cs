namespace Godbert.Controls;

sealed record Named<T>(string Name, T Value)
{
    public override string ToString() => Name;
}
