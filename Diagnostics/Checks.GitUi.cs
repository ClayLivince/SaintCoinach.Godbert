using Avalonia.VisualTree;
using Godbert.Desktop;
using Godbert.Versions;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckGitUi()
    {
        var args = Environment.GetCommandLineArgs();
        settings.Git = new GitSources { Definitions = args[^2], Paths = args[^1] };
        settings.Root = root;
        settings.VersionDirectory = Path.Combine(Settings.Folder, "versions");
        var report = await settings.Git.Sync(settings, token);
        Log(report);
        Require(
            !report.Contains("failed") && settings.Git.DefinitionRoot != "" && settings.Paths!.Ready,
            "Git sources"
        );
        var resolved = await settings.Catalog.Resolve(settings, token);
        Require(File.Exists(Path.Combine(resolved, "Item.json")), "Git definitions");
        Log("Selected definitions: " + resolved);
        Require(settings.Remark("1") == "Crafting & Gathering Action", "Git remarks");
        settings.Notes["1"] = "Override";
        settings.LoadPublicRemarks();
        Require(settings.Remark("1") == "Override", "Local remarks");
        var view = new Shell(null, settings, true)
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            Position = new PixelPoint(-30000, -30000),
        };
        view.Show();
        try
        {
            await view.Connect(PageId.GitData, root, Language.English);
            await Task.Delay(500);
            Require(
                view.GetVisualDescendants()
                    .OfType<Button>()
                    .Any(b => b.Content as string == UiText.Workspace_SaveSync),
                "Git tab"
            );
            using var shot = new RenderTargetBitmap(
                new PixelSize((int)view.Bounds.Width, (int)view.Bounds.Height)
            );
            shot.Render((Control)view.Content!);
            shot.Save(Path.Combine(scratch, "git.png"), new PngBitmapEncoderOptions());
            var entry = GitVersion.List(settings.Git.VersionRoot).First(x => x.Region == "benchmark");
            var file = await Task.Run(() => VersionStore.Import(settings.VersionDirectory, entry, token));
            Require(File.Exists(file), "Rebuild cache");
            Require(
                VersionStore.ReadLayout(
                    VersionStore.Read(settings.VersionDirectory).Single(item => item.File == file),
                    "Item"
                ) != null,
                "Layout"
            );
            try
            {
                VersionStore.Import(settings.VersionDirectory, entry with { Items = "bad" }, token);
                throw new Exception("Accepted corrupt inventory");
            }
            catch (InvalidDataException) { }
            settings.ShowReviewCenter = true;
            view.RefreshSidebarVisibility();
            view.Navigate(PageId.Review);
            await Task.Delay(350);
            var tabs = view.GetVisualDescendants().OfType<TabControl>().Single();
            tabs.SelectedItem = tabs
                .Items.OfType<TabItem>()
                .Single(item => Equals(item.Header, UiText.Shell_GitHubPRs));
            await Task.Delay(250);
            var credentials = tabs.GetVisualDescendants()
                .OfType<TextBox>()
                .Where(box => box.PasswordChar != default)
                .ToArray();
            Require(
                credentials.Length == 2 && credentials.All(box => string.IsNullOrEmpty(box.Text)),
                "PR credentials must be empty masked fields in Review Center"
            );
            Log("Git UI, import, integrity and Review Center credentials OK");
            Log("DONE");
        }
        finally
        {
            view.Close();
        }
    }
}
