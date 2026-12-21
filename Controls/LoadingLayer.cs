namespace Godbert.Controls;

sealed class LoadingLayer : Border
{
    int pending;

    public LoadingLayer()
    {
        IsVisible = false;
        Background = ColorOf("#60101720");
        var box = CreateCard(
            VerticalStack(
                CreateLabel(UiText.Common_Loading),
                new ProgressBar
                {
                    IsIndeterminate = true,
                    Width = 112,
                    Height = 4,
                }
            )
        );
        box.HorizontalAlignment = HorizontalAlignment.Center;
        box.VerticalAlignment = VerticalAlignment.Center;
        Child = box;
    }

    public IDisposable BeginLoad()
    {
        pending++;
        IsVisible = true;
        return new Scope(this);
    }

    sealed class Scope(LoadingLayer owner) : IDisposable
    {
        public void Dispose() => owner.IsVisible = --owner.pending > 0;
    }
}
