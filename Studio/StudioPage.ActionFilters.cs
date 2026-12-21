using Avalonia.Platform;
using Godbert.Controls;

namespace Godbert.Studio;

sealed partial class StudioPage
{
    readonly ComboBox ownerFilter = CreateComboBox(
        new[]
        {
            UiText.Studio_AllActions,
            UiText.Studio_Player,
            UiText.Studio_Monster,
            UiText.Studio_Mount,
            UiText.Studio_Other,
        }
    );
    readonly WrapPanel jobsPanel = new() { ItemSpacing = 2, LineSpacing = 2 };
    readonly ScrollViewer jobsScroll = new() { MaxHeight = 174, IsVisible = false };
    Xiv.ActionIndex? actionIndex;
    int selectedJob;

    bool MatchesAction(Subject subject)
    {
        if (subject.Sheet != "Action" || ownerFilter.SelectedIndex <= 0)
            return true;
        var info = actionIndex?[subject.Id];
        return info?.Owner == (Xiv.ActionOwner)ownerFilter.SelectedIndex
            && (info.Owner != Xiv.ActionOwner.Player || selectedJob == 0 || info.Jobs.Contains(selectedJob));
    }

    void BuildJobs()
    {
        jobsPanel.Children.Clear();
        if (actionIndex == null)
            return;
        var active = entries.SelectMany(e => actionIndex[e.Id].Jobs).ToHashSet();
        if (!active.Contains(selectedJob))
            selectedJob = 0;
        void Paint()
        {
            foreach (var b in jobsPanel.Children.OfType<Button>())
            {
                bool on = b.Tag is int id && id == selectedJob;
                b.Background = on ? NavActive : Brushes.Transparent;
                b.BorderBrush = on ? Gold : Brushes.Transparent;
            }
        }
        foreach (var job in actionIndex.Jobs.Where(j => active.Contains(j.Id)))
        {
            Control content = CreateLabel(
                string.IsNullOrWhiteSpace(job.Abbreviation) ? job.Id.ToString() : job.Abbreviation,
                10
            );
            if (job.Icon > 0)
            {
                if (!categoryImages.TryGetValue(job.Icon, out var image))
                {
                    try
                    {
                        var uri = new Uri($"avares://Godbert/res/{job.Icon:D6}.png");
                        if (AssetLoader.Exists(uri))
                        {
                            using var stream = AssetLoader.Open(uri);
                            image = new Bitmap(stream);
                        }
                        else
                            image = Pictures
                                .LoadIcon(ClientSession, job.Icon, true, false, 48, Lifetime.Token)
                                .Bitmap();
                        categoryImages[job.Icon] = image;
                    }
                    catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                    { }
                }
                if (image != null)
                    content = new Image { Source = image, Stretch = Stretch.Uniform };
            }
            var button = new Button
            {
                Tag = job.Id,
                Content = content,
                Height = 31,
                MinWidth = 31,
                Padding = new(2),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            if (content is Image)
                button.Width = 31;
            ToolTip.SetTip(button, job.Name);
            Avalonia.Automation.AutomationProperties.SetName(button, job.Name);
            button.Click += (_, _) =>
            {
                selectedJob = selectedJob == job.Id ? 0 : job.Id;
                Paint();
                Filter();
            };
            jobsPanel.Children.Add(button);
        }
        Paint();
    }
}
