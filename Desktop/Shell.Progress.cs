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
    readonly List<StatusProgress> progressOperations = new();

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
        if (background)
            progressOperations.Insert(0, operation);
        else
            progressOperations.Add(operation);
        operation.Update(0, 0);
        return operation;
    }

    // Worker callbacks can arrive after cancellation or after a new scan has replaced this one.
    internal sealed class StatusProgress(Shell shell, CancellationToken token) : IDisposable
    {
        bool IsCancelled => token.IsCancellationRequested;
        int lastCompleted;
        int lastTotal;
        string lastLabel = "";

        public void Report(int completed, int total) => ReportStage("", completed, total);

        public void ReportStage(string label, int completed, int total)
        {
            if (!token.IsCancellationRequested)
                Dispatcher.UIThread.Post(() => Update(completed, total, label));
        }

        internal void Update(int completed, int total, string label = "")
        {
            lastCompleted = completed;
            lastTotal = total;
            lastLabel = label;
            if (shell.progressOperations.LastOrDefault() != this || token.IsCancellationRequested)
                return;
            var progress = shell.operationProgress;
            progress.IsVisible = true;
            progress.IsIndeterminate = total <= 0;
            shell.progressCount.IsVisible = total > 0 || label.Length != 0;
            shell.progressCount.Text = label;
            if (total > 0)
            {
                progress.Value = 100d * completed / total;
                shell.progressCount.Text = $"{label}  {completed:N0} / {total:N0}".TrimStart();
            }
        }

        public void Dispose()
        {
            if (!shell.progressOperations.Remove(this))
                return;
            shell.progressOperations.RemoveAll(operation => operation.IsCancelled);
            if (shell.progressOperations.LastOrDefault() is { } previous)
            {
                previous.Update(previous.lastCompleted, previous.lastTotal, previous.lastLabel);
                return;
            }
            shell.operationProgress.IsIndeterminate = false;
            shell.operationProgress.IsVisible = shell.progressCount.IsVisible = false;
        }
    }
}
