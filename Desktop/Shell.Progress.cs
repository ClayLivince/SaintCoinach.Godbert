namespace Godbert.Desktop;

sealed partial class Shell
{
    readonly TextBlock clientVersion = CreateLabel("", 13, Muted);
    readonly TextBlock progressCount = CreateLabel("", 12, Muted);
    readonly ProgressBar operationProgress = new()
    {
        Width = 150,
        Height = 6,
        VerticalAlignment = VerticalAlignment.Center,
        IsVisible = false,
    };
    StatusProgress? activeProgress;

    Grid CreateStatusBar()
    {
        status.TextTrimming = TextTrimming.CharacterEllipsis;
        clientVersion.MaxWidth = 340;
        clientVersion.TextTrimming = TextTrimming.CharacterEllipsis;
        progressCount.IsVisible = false;
        return GridWithColumns(
            "*,Auto,Auto,Auto,Auto",
            status,
            operationProgress,
            progressCount,
            cancel,
            clientVersion
        );
    }

    internal StatusProgress TrackProgress(CancellationToken token, bool background = false)
    {
        var operation = new StatusProgress(this, token);
        if (background && activeProgress != null)
            return operation;
        activeProgress = operation;
        operation.Update(0, 0);
        return operation;
    }

    // Worker callbacks can arrive after cancellation or after a new scan has replaced this one.
    internal sealed class StatusProgress(Shell shell, CancellationToken token) : IDisposable
    {
        public void Report(int completed, int total)
        {
            if (!token.IsCancellationRequested)
                Dispatcher.UIThread.Post(() => Update(completed, total));
        }

        internal void Update(int completed, int total)
        {
            if (shell.activeProgress != this || token.IsCancellationRequested)
                return;
            var progress = shell.operationProgress;
            progress.IsVisible = true;
            progress.IsIndeterminate = total <= 0;
            shell.progressCount.IsVisible = total > 0;
            if (total > 0)
            {
                progress.Value = 100d * completed / total;
                shell.progressCount.Text = $"{completed:N0} / {total:N0}";
            }
        }

        public void Dispose()
        {
            if (shell.activeProgress != this)
                return;
            shell.activeProgress = null;
            shell.operationProgress.IsIndeterminate = false;
            shell.operationProgress.IsVisible = shell.progressCount.IsVisible = false;
        }
    }
}
