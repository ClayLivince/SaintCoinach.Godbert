using Avalonia.VisualTree;
using Godbert.Controls;
using Godbert.Data;
using Godbert.Desktop;
using Godbert.Explorer;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckSwitchClient()
    {
        string other = Environment.GetCommandLineArgs().Last();
        var window = new Shell(null, settings, true)
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            Position = new PixelPoint(-30000, -30000),
        };
        window.Show();
        try
        {
            window.Navigate(PageId.Workspace);
            Require(settings.Clients.Count == 0, "Unexpected preset clients");
            await Task.Delay(350);
            var entry = window
                .Host.GetVisualDescendants()
                .OfType<TextBox>()
                .Single(x => x.PlaceholderText == UiText.Shell_GameFolderGameOrSqpack);
            entry.Text = root;
            var add = window
                .Host.GetVisualDescendants()
                .OfType<Button>()
                .Single(x => x.Content as string == UiText.Shell_AddAndConnect);
            add.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 200 && window.Data == null; i++)
                await Task.Delay(50);
            Require(window.Data != null, "Workspace add failed");

            var first = window.Data!.Packs.DataDirectory.FullName;
            Log("First: " + first);
            window.Navigate(PageId.Workspace);
            await window.Connect(PageId.Data, other);
            var bench = window.Data;
            Log("Second: " + bench.Packs.DataDirectory.FullName);
            Require(
                settings.Clients.Count == 2 && bench.Packs.DataDirectory.FullName != first,
                "Switch failed"
            );
            await Task.Delay(650);
            var item = new Sheet(bench, "Item", token);
            var action = new Sheet(bench, "Action", token);
            Log($"Item: {item.Keys.Length} {item.Status}, Action: {action.Keys.Length} {action.Status}");
            Require(item.Keys.Length > 0 && action.Keys.Length > 0, "No rows");
            using (var repo = new SaintCoinach.Schema.GameData.SqPackRepository(other))
                Require(repo.ReadFile("exd/root.exl")!.Length > 0, "Schema index2");
            foreach (var pack in bench.Archives.Where(x => x.Id >> 8 == 0x206 || x.Id == 0x060000))
            {
                var entries = Asset.List(bench, pack, "", token);
                Log($"{pack.Name}: {entries.Length}, first file {entries[0].Open().GetData().Length} bytes");
            }
            Require(bench.Archives.Any(x => x.Id >> 8 == 0x206 && x.DVariant), "Missing ex6 .d archives");
            var icons = await Task.Run(() => Pictures.Scan(bench, token));
            Require(icons.Length > 0, "No index2 icons");
            Log($"Icons: {icons.Length}");
            Log(Pictures.LoadIcon(bench, icons[0], false, true, 108, token).Info);
            await window.Connect(PageId.Workspace, Path.Combine(other, "game", "sqpack"));
            Require(settings.Clients.Count == 2, "Duplicate client");
            var active = window.Data;
            await window.Connect(PageId.Workspace, scratch);
            Require(
                window.Data == active
                    && settings.Root == Settings.ClientRoot(other)
                    && settings.Clients.Count == 2,
                "Failed connection replaced session"
            );
            var picker = window
                .GetVisualDescendants()
                .OfType<ComboBox>()
                .Single(c => c.SelectedItem is Named<string>);
            picker.SelectedIndex = 0;
            for (int i = 0; i < 200 && window.Data == active; i++)
                await Task.Delay(50);
            Require(window.Data.Packs.DataDirectory.FullName == first, "Selector did not switch back");
            window.RemoveClient(Settings.ClientRoot(other));
            Require(Settings.Load().Clients.Count == 1, "Removal not saved");
            window.RemoveClient(settings.Root);
            Require(Settings.Load().Clients.Count == 0 && window.Data == null, "Disconnect failed");
            Log("Selector, duplicate, rollback, persistence and removal passed");
        }
        finally
        {
            window.Close();
        }
        Log("DONE");
    }
}
