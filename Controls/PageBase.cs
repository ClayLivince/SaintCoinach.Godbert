using Godbert.Desktop;
using Godbert.Versions;
using Godbert.Workspace;

namespace Godbert.Controls;

abstract partial class PageBase(Shell shell) : IDisposable
{
    protected readonly Shell OwnerWindow = shell;
    protected readonly Session ClientSession = shell.Data;
    public Control View { get; protected set; } = null!;

    internal virtual Task<VersionKey?> VersionItem() => Task.FromResult<VersionKey?>(null);

    protected readonly VersionSelection? VersionFilter = shell.Selection;
    protected readonly VersionKey? Initial = shell.FocusItem;

    protected bool Included(string kind, string scope, string id) =>
        VersionFilter?.Matches(kind, scope, id) ?? true;

    protected string ExpansionName(int id)
    {
        if (id < 0)
            return UiText.Common_UnknownExVersion;
        string title = "";
        try
        {
            title = ClientSession.Tables.ExVersion[id].Name.ToString();
        }
        catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { }
        return string.IsNullOrWhiteSpace(title)
            ? string.Format(UiText.Common_ExVersion, id)
            : string.Format(UiText.Common_ExpansionName, id, title);
    }

    protected CancellationTokenSource Work = new();
    protected readonly CancellationTokenSource Lifetime = new();

    protected CancellationToken BeginOperation(string message)
    {
        Work.Cancel();
        Work.Dispose();
        Work = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        OwnerWindow.SetStatus(message);
        return Work.Token;
    }

    protected void RunOperation(Func<Task> task) =>
        OwnerWindow.RunTask(async () =>
        {
            try
            {
                await task();
            }
            catch (Exception) when (Lifetime.IsCancellationRequested) { }
        });

    public virtual void Cancel()
    {
        Work.Cancel();
        OwnerWindow.SetStatus(UiText.Common_Cancelled);
    }

    public virtual void Dispose()
    {
        Lifetime.Cancel();
        Work.Cancel();
        Work.Dispose();
    }
}
