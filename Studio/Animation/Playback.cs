namespace Godbert.Studio.Animation;

sealed class Playback : Window
{
    public Playback(SC.PackCollection source, string path, byte[] bytes, Func<string?> selected)
    {
        Title = string.Format(UiText.Common_WindowTitle, path);
        Width = 990;
        Height = 760;
        MinWidth = 690;
        MinHeight = 520;
        Background = CanvasBg;
        var panel = new PlaybackPanel(source, bytes, selected, path: path);
        Content = panel;
        Closed += (_, _) => panel.Dispose();
    }
}
