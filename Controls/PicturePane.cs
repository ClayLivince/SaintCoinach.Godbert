namespace Godbert.Controls;

sealed class PicturePane : IDisposable
{
    readonly TextBlock info = CreateLabel("", 12, Muted);
    public Control View { get; }
    internal PictureViewport ImageFrame { get; } = new();

    public PicturePane()
    {
        var frame = ImageFrame;
        View = GridWithRows(
            "*,Auto,Auto",
            frame,
            info,
            HorizontalStack(
                CreateButton("-", () => frame.Scale(.8)),
                CreateButton(UiText.Image_Fit, () => frame.Reset()),
                CreateButton("1:1", () => frame.Reset(true)),
                CreateButton("+", () => frame.Scale(1.25))
            )
        );
    }

    public void Show(Pixels p)
    {
        ImageFrame.Show(p);
        info.Text = p.Info;
        ToolTip.SetTip(info, p.Info);
    }

    public void Dispose()
    {
        ImageFrame.Dispose();
        info.Text = "";
    }
}
