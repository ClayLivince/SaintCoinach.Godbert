# Godbert (v2)

Godbert is a desktop browser for the files in your local installation of **Final Fantasy XIV**. Look up an item, try it on a character, listen to a zone's music, or fly through a map. You can also inspect the underlying files and compare what changed between client builds.

Godbert uses [SaintCoinach V2](https://github.com/ClayLivince/SaintCoinach/tree/v2/core) to read game data and Avalonia for the desktop interface.

[Feature tour and screenshots](https://www.cyanclay.org/general/godbert-v2-features-and-images/) · [Report an issue](https://github.com/ClayLivince/SaintCoinach.Godbert/issues)

## First launch

The current portable build targets **Windows x64** and includes the .NET runtime. You need a local game installation. The game itself can stay closed.

1. Extract the entire ZIP to a writable folder. Keep `Godbert.exe` next to the `lib` folder and launch it from there.
2. If prompted for Git, use an existing installation, let Godbert install MinGit, or choose **Work offline**. Git keeps sheet definitions and file paths up to date.
3. If Godbert offers to set up the path catalog, you can let it finish in the background. Pages that only need game tables are available while the catalog is being prepared.
4. Select the game installation folder containing `game\sqpack`. Selecting `game` or `sqpack` also works. Use the client and language selectors in the sidebar to change what you're browsing.

To add another installation or change update settings, open **Workspace**. Each client offers the languages it contains.

## Things to try

| Page | Try this |
| --- | --- |
| **Data** | Open `Item`, follow a linked row, then use the eye menu to hide field groups or freeze individual columns. |
| **Icons** | Search by ID or set, preview high-resolution variants, and copy or export the selected icons. |
| **Sounds** | Search for a zone in BGM, browse Orchestrion rolls, or filter voices by language and category. |
| **Maps** | Filter maps by expansion and inspect a zone in 2D. |
| **3D Studio** | Try on equipment, play an action or cutscene, inspect effects, or open a territory and enable **Fly**. |
| **Explorer** | Open a known game path or browse an archive by folder or file type. Inspect structures, raw bytes, UI layouts and font atlases. |
| **Versions** | Compare snapshots to find new entries across builds. Check the client name as well as the build number for regional releases. |
| **Definitions** | Inspect how physical sheet columns map to named fields. Save edits in a working copy if you maintain custom definitions. |

In **Fly** mode, drag to look around, use **WASD** to move, **Space** to ascend and **Ctrl** to descend. Hold **Shift** to double the speed. Outside flight, **Space** toggles the active player.

3D scenes are previews. Materials, effects and cutscene branches can differ from in-game playback. When reporting a problem, include the client build, language, row ID or file path, and the steps to reproduce it.

## Where the data comes from

Game assets are read from your client. The two Git repositories supply metadata.

- [SaintCoinach.Definitions](https://github.com/ClayLivince/SaintCoinach.Definitions/tree/v2) maps game tables to named fields and links. Embedded definitions are available offline.
- [SaintCoinach.Paths](https://github.com/ClayLivince/SaintCoinach.Paths) supplies known file paths, icon remarks and version inventories. Godbert can build a missing `hashlist.db` from this catalog. Until paths are known, Explorer may show hashes in place of names.

The portable build normally keeps Git checkouts in `Data\Git` beside the executable. Settings and `godbert.log` live in `%LOCALAPPDATA%\Godbert.V2`. If the program directory is read-only, Git checkouts can also live under that profile. **Workspace** provides manual updates and local path scans.

## Build from source

Use the .NET 10 SDK or a compatible newer SDK with .NET 10 targeting support. Clone Godbert and SaintCoinach into sibling directories. The recursive clone includes the [definition data](https://github.com/ClayLivince/SaintCoinach.Definitions/tree/v2) that SaintCoinach embeds at build time. You can build Godbert without cloning `SaintCoinach.Schema` or `SaintCoinach.Paths`.

```powershell
git clone --branch v2/core --recurse-submodules https://github.com/ClayLivince/SaintCoinach.git SaintCoinach.V2
git clone https://github.com/ClayLivince/SaintCoinach.Godbert.git Godbert
cd Godbert
dotnet run --project Godbert.csproj -c Debug
```

For existing checkouts, run `git -C ../SaintCoinach.V2 submodule update --init --recursive` from Godbert. If SaintCoinach lives elsewhere, pass `-p:SaintCoinachRoot="D:\src\SaintCoinach.V2"` to MSBuild.

The **Definitions** page uses [Godbert.DefinitionTools](DefinitionTools/Godbert.DefinitionTools.csproj) for editing and migration. It relies on the `SaintCoinach.Definitions` project in SaintCoinach to read definitions. By default, **Workspace** updates a separate local copy of the data at runtime.

### Portable builds

On Windows, `dotnet build Godbert.csproj -c Release` also creates a self-contained package. A local `hashlist.db` in the project root is included when present. Local settings are excluded.

```text
../Godbert-archive/<yyMMdd-HHmm>/Godbert-win-x64-<yyMMdd-HHmm>.zip
```

Use `-p:AutoPackage=false` to skip packaging. Run `Test-FirstRun.cmd` to extract the latest Windows package into a temporary folder with an isolated profile. Reopen the executable in that folder to test a second launch.
