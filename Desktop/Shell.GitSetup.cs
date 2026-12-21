using SaintCoinach.Distribution;

namespace Godbert.Desktop;

sealed partial class Shell
{
    internal async Task<bool> EnsureGit()
    {
        if (GitRuntime.Find() != null)
            return true;
        var message = CreateLabel(UiText.Workspace_DownloadGitPrompt, 14);
        message.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var dialog = new Window
        {
            Title = UiText.Workspace_GitForGodbert,
            Width = 570,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
        dialog.Closed += (_, _) => cancel.Cancel();
        var install = new Button
        {
            Content = UiText.Workspace_DownloadMinGit,
            IsVisible = OperatingSystem.IsWindows() && Environment.Is64BitOperatingSystem,
        };
        install.Click += async (_, _) =>
        {
            install.IsEnabled = false;
            message.Text = UiText.Workspace_DownloadingAndVerifyingMinGit;
            try
            {
                await GitRuntime.Install(cancel.Token);
                if (!cancel.IsCancellationRequested)
                    dialog.Close(GitRuntime.Find() != null);
            }
            catch (Exception e) when (!cancel.IsCancellationRequested)
            {
                message.Text = e.Message;
                install.IsEnabled = true;
            }
            catch (Exception) when (cancel.IsCancellationRequested) { }
        };
        dialog.Content = new Border
        {
            Padding = new Thickness(22),
            Child = VerticalStack(
                message,
                HorizontalStack(
                    install,
                    CreateButton(
                        UiText.Workspace_GitWebsite,
                        () =>
                        {
                            try
                            {
                                System.Diagnostics.Process.Start(
                                    new System.Diagnostics.ProcessStartInfo(
                                        "https://git-scm.com/downloads/win"
                                    )
                                    {
                                        UseShellExecute = true,
                                    }
                                );
                            }
                            catch (Exception e)
                            {
                                message.Text = e.Message;
                            }
                        }
                    ),
                    CreateButton(
                        UiText.Workspace_Retry,
                        () =>
                        {
                            if (GitRuntime.Find() != null)
                                dialog.Close(true);
                            else
                                message.Text = UiText.Workspace_GitWasNotFoundInstallGitAnd;
                        }
                    ),
                    CreateButton(UiText.Workspace_WorkOffline, () => dialog.Close(false))
                )
            ),
        };
        return await dialog.ShowDialog<bool>(this);
    }
}
