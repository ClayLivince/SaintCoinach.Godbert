using System.IO.Compression;
using System.Security.Cryptography;
using Godbert.Workspace;
using SaintCoinach.Distribution;

namespace Godbert.Definitions;

sealed class DefinitionCatalog
{
    public string Repository { get; set; } = "ClayLivince/SaintCoinach.Definitions";
    public string PublicKey { get; set; } = "";
    public string LocalFeed { get; set; } = "";
    public bool AutoUpdate { get; set; }
    public bool UseRelease { get; set; }
    public string Branch { get; set; } = "local";
    public static string Home => Path.Combine(Settings.Folder, "definition-center");

    public static void Check(string path, string client)
    {
        ReleaseValidation.Validate(path);
        using var game = ARealmReversed.OpenLocal(path, Language.None, new GameClient(client));
        var results = game.CheckLayouts(game.DefaultLanguage);
        var bad = results.Where(x => !x.Compatible && x.Status != LayoutStatus.Absent).ToArray();
        if (results.Count == 0 || bad.Length != 0)
            throw new InvalidDataException(
                string.Format(UiText.Definitions_IncompatibleSheets, bad.Length)
                    + string.Join(", ", bad.Take(6).Select(x => x.Sheet + " " + x.Status))
            );
    }

    public DefinitionFeed Feed(string client)
    {
        if (!PublicKey.StartsWith("-----BEGIN PUBLIC KEY-----"))
            throw new InvalidOperationException(UiText.Definitions_ConfigureATrustedSigningKeyFirst);
        string source =
            LocalFeed == "" ? $"https://github.com/{Repository}/releases/latest/download" : LocalFeed;
        if (LocalFeed != "" && !Path.IsPathFullyQualified(LocalFeed))
            throw new ArgumentException(UiText.Definitions_AbsoluteReleasePathRequired);
        return new(
            source,
            PublicKey,
            Path.Combine(Home, "cache", SignedFeed.Digest(System.Text.Encoding.UTF8.GetBytes(PublicKey))),
            path => Check(path, client)
        );
    }

    public string ReviewRoot()
    {
        if (UseRelease && LocalFeed == "" && PublicKey != "" && Feed("").Installed() is { } installed)
            return Path.Combine(Home, "remote", installed.Shards.Single().Sha256);
        return Path.Combine(Home, "review");
    }

    public DefinitionReview CreateReview(string client) => new(ReviewRoot(), dir => Check(dir, client));

    public string Baseline(string client)
    {
        if (UseRelease)
        {
            var feed = Feed(client);
            if (feed.Installed() is { } r)
                return feed.Folder(r);
        }
        string path = Path.Combine(
            Home,
            "bundles-v2",
            typeof(ARealmReversed).Assembly.ManifestModule.ModuleVersionId.ToString("N")
        );
        if (!Directory.Exists(path))
        {
            using var zip =
                typeof(ARealmReversed).Assembly.GetManifestResourceStream("SaintCoinach.Sheets.zip")
                ?? throw new IOException(UiText.Definitions_MissingBundle);
            string tmp = path + "." + Guid.NewGuid().ToString("N");
            ZipFile.ExtractToDirectory(zip, tmp);
            Directory.CreateDirectory(Path.Combine(tmp, "config"));
            foreach (
                var rule in Directory.EnumerateFiles(
                    Path.Combine(AppContext.BaseDirectory, "config"),
                    "*.json"
                )
            )
                File.Copy(rule, Path.Combine(tmp, "config", Path.GetFileName(rule)), true);
            try
            {
                Directory.Move(tmp, path);
            }
            catch (IOException) when (Directory.Exists(path))
            {
                Directory.Delete(tmp, true);
            }
        }
        return path;
    }

    public async Task<string> Resolve(Settings pref, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(pref.Definitions))
            return pref.Definitions;
        if (Directory.Exists(pref.Git.DefinitionRoot))
        {
            var root = pref.Git.DefinitionRoot;
            try
            {
                string Signature()
                {
                    using var excel = new SaintCoinach.Schema.GameData.GameExcel(pref.Root);
                    return ClientSignature.Compute(
                        excel.SheetNames.Select(name =>
                            SaintCoinach.Schema.Layout.SheetLayout.FromHeader(
                                excel.GetHeader(name) ?? throw new InvalidDataException(name)
                            )
                        )
                    );
                }
                return await GitData.MatchDefinitions(
                        Path.GetDirectoryName(root)!,
                        Signature,
                        Path.Combine(Home, "matched"),
                        path => ReleaseValidation.Validate(path),
                        ct
                    ) ?? root;
            }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
            {
                Settings.Log(string.Format(UiText.Definitions_UsingCheckoutFallback, e.Message));
                return root;
            }
        }
        if (!UseRelease)
            return "";
        try
        {
            var feed = Feed(pref.Root);
            if (AutoUpdate)
            {
                try
                {
                    return feed.Folder(await feed.Update(ct));
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Settings.Log(string.Format(UiText.Definitions_Definitions, e.Message));
                }
            }
            if (feed.Installed() is { } r)
            {
                feed.CheckInstalled(r, ct);
                return feed.Folder(r);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Settings.Log(string.Format(UiText.Definitions_FallingBackToBundledDefinitions, e.Message));
        }
        return "";
    }

    public string CreateLocalKey()
    {
        Directory.CreateDirectory(Home);
        var path = Path.Combine(Home, "local.pem");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        if (File.Exists(path))
            key.ImportFromPem(File.ReadAllText(path));
        else
        {
            using var writer = new StreamWriter(File.Open(path, FileMode.CreateNew));
            writer.Write(key.ExportPkcs8PrivateKeyPem());
        }
        PublicKey = key.ExportSubjectPublicKeyInfoPem();
        LocalFeed = Path.Combine(Home, "feed");
        File.WriteAllText(Path.Combine(Home, "public.pem"), PublicKey);
        return path;
    }
}
