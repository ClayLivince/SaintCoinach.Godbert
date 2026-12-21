using Godbert.Explorer;
using Godbert.Reviews;

namespace Godbert.Workspace;

sealed class Session : IDisposable
{
    public ARealmReversed Game { get; }
    public Language Language => GameData.Language;
    public IReadOnlyList<Language> SupportedLanguages { get; }
    public PackInfo[] Archives { get; }
    public ObservedPaths? Discoveries { get; private set; }

    public void StartDiscovery(string client) => Discoveries = new(Packs, client);

    public bool Partial { get; }
    public bool TablesOnly => Archives.Length > 0 && Archives.All(p => p.Id >> 16 == 0x0a);
    public ExCollection GameData { get; }
    public ExcelReader Excel => GameData.Reader;
    public SC.PackCollection Packs => GameData.Packs;
    public Xiv.SheetCatalog Tables => GameData.Tables;
    readonly MaterialSources? materials;

    public Session(string path, string definitions, Language requested, IEnumerable<string>? clients = null)
    {
        Game = ARealmReversed.OpenLocal(
            string.IsNullOrWhiteSpace(definitions) ? null : definitions,
            Language.None,
            new GameClient(path) { AllowPartialSheets = true, AllowInferredColumns = true }
        );
        try
        {
            var detected = Game
                .Languages.Where(language => language is not (Language.None or Language.Unsupported))
                .Distinct()
                .ToArray();
            Language[] installed = [];
            try
            {
                var reader = Game.GameData.Reader;
                if (reader.SheetExists<Xiv.Item>())
                    installed = detected.Intersect(reader.GetInstalledLanguages<Xiv.Item>()).ToArray();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Settings.Log(error.Message);
            }
            // Benchmarks may ship only fragments. DetectLanguages already checks actual local pages.
            SupportedLanguages = installed.Length > 0 ? installed : detected;
            var preferred =
                SupportedLanguages.Contains(requested) ? requested
                : SupportedLanguages.Contains(Game.DefaultLanguage) ? Game.DefaultLanguage
                : SupportedLanguages.FirstOrDefault(Game.DefaultLanguage);
            GameData = Game.GameData.In(preferred);
            Partial = installed.Length == 0;
            Archives = PackInfo.Find(this).ToArray();
            foreach (var warning in Game.ReleaseWarnings)
                Settings.Log(warning);
            if (Partial && clients != null)
                materials = new(Packs, clients.Select(c => Path.Combine(c, "game", "sqpack")));
        }
        catch
        {
            Game.Dispose();
            throw;
        }
    }

    Task<Xiv.QuestCutsceneIndex>? questCutscenes;

    public Task<Xiv.QuestCutsceneIndex> QuestCutscenes(CancellationToken token)
    {
        lock (animationLifetime)
        {
            var lifetime = animationLifetime.Token;
            lifetime.ThrowIfCancellationRequested();
            return (
                questCutscenes ??= Task.Run(() => Xiv.QuestCutsceneIndex.Build(GameData, lifetime), lifetime)
            ).WaitAsync(token);
        }
    }

    Task<ILookup<(ushort Model, string Clip), MonsterAction>>? actions;

    public Task<ILookup<(ushort Model, string Clip), MonsterAction>> MonsterActions()
    {
        lock (animationLifetime)
            return actions ??= Task.Run(() => MonsterAction.ByModel(GameData, animationLifetime.Token));
    }

    internal string? PetName(int row, string? path, CancellationToken ct) => Mounts(ct).Pet(row, path);

    Xiv.MountIndex? mounts;

    Xiv.MountIndex Mounts(CancellationToken ct) => mounts ??= Xiv.MountIndex.Build(Tables, ct, Settings.Log);

    internal string? MountName(int row, CancellationToken ct) => Mounts(ct).Name(row);

    internal string? MountName(string path, CancellationToken ct) => Mounts(ct).Name(path);

    internal bool MultiMount(int row, string path, CancellationToken ct) => Mounts(ct).IsMulti(row, path);

    internal volatile int AnimationProgress;
    readonly CancellationTokenSource animationLifetime = new();
    Task<ILookup<ushort, PapFile.MonsterAnimation>>? animations,
        demiAnimations;

    public Task<ILookup<ushort, PapFile.MonsterAnimation>> MonsterAnimations(bool demi = false)
    {
        lock (animationLifetime)
        {
            if (demi)
            {
                if (demiAnimations == null || demiAnimations.IsFaulted)
                    demiAnimations = Task.Run(() =>
                        PapFile.MonsterAnimations(
                            Packs,
                            animationLifetime.Token,
                            Path.Combine(Settings.Folder, "Animations"),
                            p => AnimationProgress = p,
                            2
                        )
                    );
                return demiAnimations;
            }
            if (animations == null || animations.IsFaulted)
                animations = Task.Run(() =>
                    PapFile.MonsterAnimations(
                        Packs,
                        animationLifetime.Token,
                        Path.Combine(Settings.Folder, "Animations"),
                        percent => AnimationProgress = percent
                    )
                );
            return animations;
        }
    }

    Sounds.CutsceneDialogueIndex? dialogue;

    internal Sounds.CutsceneDialogueIndex CutsceneDialogue(CancellationToken token) =>
        dialogue ??= new Sounds.CutsceneDialogueIndex(GameData, token);

    string[]? levels;

    internal string[] Levels(CancellationToken ct)
    {
        if (levels != null)
            return levels;
        var paths = Archives
            .Where(a => a.Id >> 16 == 2)
            .SelectMany(a =>
                SaintCoinach.Graphics.Territory.DiscoverLevels(Packs.GetPack(a.Identifier, a.DVariant), ct)
            )
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToArray();
        ct.ThrowIfCancellationRequested();
        return levels = paths;
    }

    public void Dispose()
    {
        if (Discoveries != null)
            try
            {
                Discoveries.Flush();
            }
            catch (Exception e)
            {
                Settings.Log(e.Message);
            }
        animationLifetime.Cancel();
        materials?.Dispose();
        var running = Task.WhenAll(
            (Task?)animations ?? Task.CompletedTask,
            (Task?)actions ?? Task.CompletedTask,
            (Task?)questCutscenes ?? Task.CompletedTask,
            (Task?)demiAnimations ?? Task.CompletedTask
        );
        if (!running.IsCompleted)
            _ = running.ContinueWith(_ => Game.Dispose(), TaskScheduler.Default);
        else
            Game.Dispose();
    }
}
