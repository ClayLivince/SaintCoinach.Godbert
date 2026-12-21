using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    void CheckLuaClient()
    {
        using var game = new Session(
            root,
            Environment.GetCommandLineArgs().Last(),
            Language.ChineseSimplified
        );
        int count = 0,
            failed = 0;
        foreach (var file in game.Packs.GetPack(new SC.PackIdentifier(11, 0, 0)))
        {
            token.ThrowIfCancellationRequested();
            var bytes = file.GetData();
            if (!bytes.AsSpan().StartsWith("\u001bLua"u8))
                continue;
            var nodes = AssetInspector.Inspect("test.luab", bytes, token);
            if (nodes is not { Length: >= 3 } || nodes[2].Children == null)
            {
                if (failed < 5)
                    Log(nodes?.FirstOrDefault()?.Title ?? "No structure");
                failed++;
            }
            else if (count < 3)
                Log(nodes[2].Title + " " + nodes[2].Children!().ElementAt(1).Title);
            count++;
        }
        Log($"Lua {count} failed {failed}");
        Require(count > 0 && failed == 0, "Lua chunks");
        Log("DONE");
    }
}
