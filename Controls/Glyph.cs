namespace Godbert.Controls;

static class Glyph
{
    static readonly FontFamily Icons = new("avares://Godbert/Assets#Font Awesome 6 Free Solid");

    public static TextBlock Symbol(string code, int size = 16)
    {
        var text = new TextBlock
        {
            Text = code,
            FontWeight = FontWeight.Black,
            FontSize = size,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        text.FontFamily = Icons;
        return text;
    }

    public static void Set(Button button, string code, string hint) => Set(button, Symbol(code), hint);

    public static void Set(Button button, Control icon, string hint)
    {
        button.Content = icon;
        button.Width = button.Height = 32;
        button.Padding = new(0);
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.VerticalContentAlignment = VerticalAlignment.Center;
        ToolTip.SetTip(button, hint);
        Avalonia.Automation.AutomationProperties.SetName(button, hint);
    }

    public static Button Button(string code, string hint, Action click)
    {
        var button = CreateButton("", click);
        Set(button, code, hint);
        return button;
    }
}
