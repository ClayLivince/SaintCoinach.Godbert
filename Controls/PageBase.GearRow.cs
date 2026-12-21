namespace Godbert.Controls;

abstract partial class PageBase
{
    protected Control GearRow(int id, string text, bool item = true)
    {
        var picture = new Image
        {
            Width = 28,
            Height = 28,
            Stretch = Stretch.Uniform,
        };
        if (item && id > 0)
        {
            picture.AttachedToVisualTree += (_, _) =>
            {
                try
                {
                    if (ClientSession.Tables.Item[id].Icon is { Id: > 0 } icon)
                        picture.Source = Pictures
                            .LoadIcon(ClientSession, icon.Id, false, false, 32, Lifetime.Token)
                            .Bitmap();
                }
                catch (Exception e) when (e is not OutOfMemoryException) { }
            };
            picture.DetachedFromVisualTree += (_, _) =>
            {
                var bitmap = picture.Source as Bitmap;
                picture.Source = null;
                bitmap?.Dispose();
            };
        }
        return HorizontalStack(picture, CreateLabel(text));
    }
}
