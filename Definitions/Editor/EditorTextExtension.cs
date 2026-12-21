namespace Godbert.Definitions.Editor;

public sealed class EditorTextExtension(string key) : Avalonia.Markup.Xaml.MarkupExtension
{
    public override object ProvideValue(IServiceProvider provider) =>
        UiText.ResourceManager.GetString(key, UiText.Culture) ?? key;
}
