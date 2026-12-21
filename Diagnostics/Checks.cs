using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks(string root, string output)
{
    readonly CancellationToken token = CancellationToken.None;
    readonly Settings settings = Settings.Load();
    readonly string scratch = Path.Combine(Path.GetDirectoryName(output)!, "Godbert-checks");

    void Log(string message) => File.AppendAllText(output, message + Environment.NewLine);

    static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    internal static Task Run(string root, string output) => new Checks(root, output).RunSelected();

    async Task RunSelected()
    {
        File.WriteAllText(output, "Godbert checks\n");
        Directory.CreateDirectory(scratch);
        var database =
            Environment.GetCommandLineArgs().SkipWhile(a => a != "--check").Skip(3).FirstOrDefault() ?? "";
        switch (database)
        {
            case "--sheet-ui":
            case "--navigation":
                await CheckSheetUi(database);
                return;
            case "--cut-tracks":
                CheckCutsceneTracks();
                return;
            case "--cutscene":
                await CheckCutscene();
                return;
            case "--shpk-layout":
                CheckShpkLayout();
                return;
            case "--world-ui":
                await CheckWorldUi();
                return;
            case "--studio-probe":
                await CheckStudioProbe();
                return;
            case "--weapons-ui":
                await CheckWeaponsUi();
                return;
            case "--definition-ui":
                await CheckDefinitionUi();
                return;
            case "--sounds-ui":
                await CheckSounds();
                return;
            case "--explorer-ui":
                await CheckExplorerUi();
                return;
            case "--pose-ui":
                await CheckPoseUi();
                return;
            case "--viewport-lifecycle":
                await CheckViewportLifecycle();
                return;
            case "--equipment-ui":
                await CheckEquipmentUi();
                return;
            case "--studio":
                await CheckStudio();
                return;
            case "--seats":
                await CheckSeats();
                return;
            case "--mount-names":
                CheckMountNames();
                return;
            case "--mounts":
                await CheckMounts();
                return;
            case "--ride":
                await CheckRide();
                return;
            case "--material-diff":
                await CheckMaterialBindings();
                return;
            case "--depth":
            case "--depth-gl":
                await CheckDepth(database);
                return;
            case "--bundle":
                await CheckBundle();
                return;
            case "--zones":
                await CheckZones();
                return;
            case "--spatial":
                await CheckSpatial();
                return;
            case "--shaders":
                CheckShaders();
                return;
            case "--armor":
                await CheckArmor();
                return;
            case "--portrait":
            case "--portrait-gl":
                await CheckPortrait(database);
                return;
            case "--look":
                CheckLook();
                return;
            case "--pbd":
                CheckPbd();
                return;
            case "--dress":
                await CheckDress();
                return;
            case "--dress-ui":
                await CheckDressUi();
                return;
            case "--fxui":
                await CheckFxui();
                return;
            case "--links":
                await CheckLinks();
                return;
            case "--aether-uv":
                CheckAetherUv();
                return;
            case "--client-models":
                await CheckClientModels();
                return;
            case "--uv":
                await CheckUv();
                return;
            case "--skin":
                CheckSkin();
                return;
            case "--terrain-times":
            case "--terrain-hd":
                CheckTerrainTimes(database);
                return;
            case "--quest-cutscenes":
                await CheckQuestCutscenes();
                return;
            case "--vertical-fog":
                await CheckVerticalFog();
                return;
            case "--forest":
            case "--forest-gl":
            case "--forest-hd":
            case "--forest-hd-gl":
                await CheckForest(database);
                return;
            case "--monster":
                await CheckMonster();
                return;
            case "--cut-corpus":
                CheckCutCorpus();
                return;
            case "--ui-images":
                CheckUiImages();
                return;
            case "--lua-client":
                CheckLuaClient();
                return;
            case "--particle-layers":
            case "--particle-layers-gl":
                await CheckParticleLayers(database.EndsWith("-gl"));
                return;
            case "--rampart":
                await CheckRampart();
                return;
            case "--sequence":
                await CheckSequence();
                return;
            case "--studio-layout":
                CheckStudioLayout();
                return;
            case "--desktop":
                await CheckDesktop();
                return;
            case "--sidebar-settings":
                await CheckSidebarSettings();
                return;
            case "--local-paths":
                await CheckLocalPaths();
                return;
            case "--first-run":
                await CheckFirstRun();
                return;
            case "--git-startup":
                await CheckGitStartup();
                return;
            case "--git-ui":
                await CheckGitUi();
                return;
            case "--git-inventory":
                await CheckGitInventory();
                return;
            case "--history-update":
                CheckHistoryUpdate();
                return;
            case "--idle-history":
                await CheckIdleHistory();
                return;
            case "--client-versions":
                await CheckClientVersions();
                return;
            case "--versions":
            case "--inline":
                await CheckVersions(database);
                return;
            case "--capture-version":
                await CheckCaptureVersion();
                return;
            case "--schema-client":
                await CheckSchemaClient();
                return;
            case "--switch-client":
                await CheckSwitchClient();
                return;
            default:
                await CheckClient(database);
                return;
        }
    }
}
