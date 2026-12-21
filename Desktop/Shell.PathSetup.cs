using Godbert.Reviews;
using Godbert.Workspace;

namespace Godbert.Desktop;

sealed partial class Shell
{
    internal bool SettingUpPaths { get; private set; }

    async Task SetUpFirstPaths(StatusProgress progress, TaskCompletionSource backgroundRequested)
    {
        var git = Preferences.Git;
        var token = closed.Token;
        var dialog = new Window
        {
            Title = UiText.Paths_SetupTitle,
            Width = 490,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var message = CreateLabel(
            File.Exists(HashListDatabase.BundledPath) ? UiText.Paths_SetupBundled : UiText.Paths_SetupMissing,
            16
        );
        message.TextWrapping = TextWrapping.Wrap;
        var hint = CreateLabel(UiText.Paths_SetupHint, 13, Muted);
        hint.TextWrapping = TextWrapping.Wrap;
        var bar = new ProgressBar
        {
            Height = 6,
            IsIndeterminate = true,
            IsVisible = false,
        };
        Task? import = null;
        var yes = new Button
        {
            Content = UiText.Paths_SetupYes,
            Classes = { "accent" },
            IsDefault = true,
        };
        var background = new Button { Content = UiText.Paths_SetupBackground };
        var later = CreateButton(UiText.Paths_SetupLater, () => dialog.Close());
        yes.Click += (_, _) => StartImport();
        background.Click += (_, _) =>
        {
            StartImport();
            dialog.Close();
        };
        var buttons = HorizontalStack(later, background, yes);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        var content = VerticalStack(message, bar, hint, buttons);
        content.Spacing = 14;
        dialog.Content = new Border { Padding = new Thickness(22), Child = content };

        void ShowProgress(string stage, int completed, int total)
        {
            if (!SettingUpPaths || token.IsCancellationRequested)
                return;
            progress.Update(completed, total, stage);
            if (!dialog.IsVisible)
                return;
            bar.IsIndeterminate = total <= 0;
            if (total > 0)
                bar.Value = 100d * completed / total;
            message.Text = total > 0 ? $"{stage}  {completed:N0} / {total:N0}" : stage;
        }

        void StartImport()
        {
            if (import != null)
                return;
            SettingUpPaths = true;
            yes.IsDefault = false;
            later.IsVisible = yes.IsVisible = false;
            bar.IsVisible = true;
            ShowProgress(UiText.Workspace_GitPaths, 0, 0);
            import = ImportAsync();
        }

        async Task ImportAsync()
        {
            // Closing the dialog only changes where progress is shown. The shell owns the transfer.
            await Task.Yield();
            try
            {
                token.ThrowIfCancellationRequested();
                await git.SyncPaths(
                    Preferences,
                    token,
                    (stage, done, total) => Dispatcher.UIThread.Post(() => ShowProgress(stage, done, total))
                );
                token.ThrowIfCancellationRequested();
                if (!Preferences.TrySave())
                    throw new IOException(UiText.Definitions_SettingsFailed);
                Settings.Log(string.Format(UiText.Workspace_OK, UiText.Workspace_PublicData));
                SetStatus(UiText.Paths_SetupComplete);
                if (dialog.IsVisible)
                    dialog.Close();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                var failure = string.Format(UiText.Paths_SetupFailed, error.Message);
                Settings.Log(failure);
                if (token.IsCancellationRequested)
                    return;
                SetStatus(failure);
                if (dialog.IsVisible)
                {
                    message.Text = failure;
                    message.MaxHeight = 180;
                    ToolTip.SetTip(message, failure);
                    hint.IsVisible = bar.IsVisible = background.IsVisible = false;
                    later.Content = UiText.Common_Close;
                    later.IsVisible = true;
                }
            }
            finally
            {
                SettingUpPaths = false;
            }
        }

        // Definitions can finish while the user decides. Don't run the Paths timeout during the prompt.
        var definitions = git.Sync(
            Preferences,
            token,
            (stage, done, total) =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (!SettingUpPaths)
                        progress.Update(done, total, stage);
                });
            },
            includePaths: false
        );
        await dialog.ShowDialog(this);
        if (import is { IsCompleted: false })
            backgroundRequested.TrySetResult();
        if (import != null)
            await import;
        if (!definitions.IsCompleted && !token.IsCancellationRequested)
            progress.Update(0, 0, UiText.Workspace_GitDefinitions);
        Settings.Log(await definitions);
    }
}
