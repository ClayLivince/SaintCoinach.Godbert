using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SaintCoinach.Definitions;
using SaintCoinach.Distribution;

static void Assert(bool condition)
{
    if (!condition)
        throw new Exception("Assertion failed");
}
static void Reject(Action operation)
{
    try
    {
        operation();
    }
    catch (Exception e)
        when (e
                is IOException
                    or InvalidDataException
                    or CryptographicException
                    or JsonException
                    or ArgumentException
        )
    {
        return;
    }
    throw new Exception("Unsafe acceptance");
}
var root = Directory.CreateTempSubdirectory("sc-def-").FullName;
try
{
    var batch = JsonSerializer.SerializeToUtf8Bytes(
        new SaintCoinach.Paths.Proposal(
            1,
            [SaintCoinach.Paths.Candidate.Create("060000", "ui/example/one.tex", "both")]
        ),
        SaintCoinach.Paths.Proposal.Json
    );
    var paths = new FakePathFork();
    Assert(
        await SaintCoinach.Paths.Review.Submit("upstream/paths", batch, default, "test", paths) == "mock-pr"
    );
    Assert(paths.Forks == 1 && paths.Commits == 1 && paths.PRs == 1);
    Console.WriteLine("PASS: path fork, branch, commit and PR mock");
    var hub = new DefinitionReview(root, path => ReleaseValidation.Validate(path));
    hub.Initialize(args.Single());
    var key = ECDsa.Create();
    var feed = new DefinitionFeed(
        Path.Combine(root, "feed"),
        key.ExportSubjectPublicKeyInfoPem(),
        Path.Combine(root, "cache"),
        path => ReleaseValidation.Validate(path)
    );
    var pem = key.ExportPkcs8PrivateKeyPem();
    var first = hub.Publish(feed, pem);
    await feed.Update();
    var file = Path.Combine(hub.Checkout("feature"), "Action.json");
    var original = File.ReadAllBytes(file);
    File.AppendAllText(file, "\n");
    var proposal = hub.Compare("feature", "Action test");
    Assert(proposal.Changes.Length == 1);
    string Stage(Submission p) => hub.Submit(JsonSerializer.SerializeToUtf8Bytes(p));
    Reject(() => Stage(proposal with { Changes = [proposal.Changes[0] with { File = "../bad.json" }] }));
    Reject(() => hub.Work("../escape"));
    var bad = Stage(proposal with { Changes = [proposal.Changes[0] with { Content = "{}"u8.ToArray() }] });
    Reject(() => hub.Decide(bad, true, "invalid"));
    hub.Decide(bad, false, "invalid");
    var id = Stage(proposal);
    var stale = Stage(proposal with { Message = "concurrent edit" });
    var handler = new FakeGitHub(original, File.ReadAllBytes(file));
    using (var github = new GitHubDefinitions("owner/repo", default, handler))
    {
        Assert(await github.Submit(proposal, hub.Current) == "test-url");
        var pr = await github.Read(7);
        Assert(pr.Proposal.Changes.Single().Content.SequenceEqual(File.ReadAllBytes(file)));
        Assert(await github.Review(7, pr.Sha, true, "approved") == "test-review");
        handler.Changed = true;
        Reject(() => github.Review(7, pr.Sha, true, "stale").GetAwaiter().GetResult());
    }
    hub.Decide(id, true, "verified");
    Reject(() => hub.Decide(stale, true, "stale"));
    hub.Sync("feature");
    Assert(hub.Compare("feature", "synced").Changes.Length == 0);
    Assert(hub.Pending().Single() == stale);
    var second = hub.Publish(feed, pem);
    Assert(second.Sequence == 2);
    var zip = Path.Combine(feed.Location, second.Shards.Single().FileName());
    var saved = File.ReadAllBytes(zip);
    File.WriteAllBytes(zip, [0]);
    Reject(() => feed.Update().GetAwaiter().GetResult());
    Assert(feed.Installed()!.Sequence == 1);
    File.WriteAllBytes(zip, saved);
    await feed.Update();
    Assert(
        File.ReadAllBytes(Path.Combine(feed.Folder(second), "Action.json"))
            .SequenceEqual(File.ReadAllBytes(file))
    );
    Assert(feed.Rollback().Sequence == 1);
    Assert(File.ReadAllBytes(Path.Combine(feed.Folder(first), "Action.json")).SequenceEqual(original));
    Assert((feed with { Location = "https://mirror.invalid" }).Installed() != null);
    Reject(() => (feed with { Location = "https://mirror.invalid" }).Update().GetAwaiter().GetResult());
    Console.WriteLine(
        "PASS: branch, review, reject, invalid layout, stale, signed update, corrupt ZIP, rollback, GitHub PR mock, stale head, non-GitHub blocked"
    );
}
finally
{
    Directory.Delete(root, true);
}

sealed class FakeGitHub(byte[] old, byte[] changed) : HttpMessageHandler
{
    public bool Changed;

    static string Blob(byte[] data) =>
        Convert.ToHexStringLower(
            SHA1.HashData([.. Encoding.ASCII.GetBytes($"blob {data.Length}\0"), .. data])
        );

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri!;
        if (uri.Host != "api.github.com")
            throw new Exception();
        object result = uri.AbsolutePath switch
        {
            "/user" => new { login = "owner" },
            "/repos/owner/repo/commits/v2" => new
            {
                sha = "base",
                commit = new { tree = new { sha = "tree" } },
            },
            "/repos/owner/repo/git/trees/tree" => new
            {
                truncated = false,
                tree = new[] { new { path = "Definitions/Action.json", sha = Blob(old) } },
            },
            "/repos/owner/repo/git/trees"
            or "/repos/owner/repo/git/commits"
            or "/repos/owner/repo/git/refs" => new { sha = "sha" },
            "/repos/owner/repo/pulls" when request.Method == HttpMethod.Get => Array.Empty<object>(),
            "/repos/owner/repo/pulls" => new { html_url = "test-url" },
            "/repos/owner/repo/pulls/7" => new
            {
                title = "Action test",
                state = "open",
                @base = new { @ref = "v2", sha = "base" },
                head = new { sha = Changed ? "other" : "head" },
                changed_files = 1,
            },
            "/repos/owner/repo/pulls/7/files" => new[]
            {
                new
                {
                    filename = "Definitions/Action.json",
                    sha = Blob(changed),
                    status = "modified",
                },
            },
            "/repos/owner/repo/contents/Definitions/Action.json" => new
            {
                type = "file",
                encoding = "base64",
                content = Convert.ToBase64String(uri.Query == "?ref=base" ? old : changed),
            },
            "/repos/owner/repo/pulls/7/reviews" => new { html_url = "test-review" },
            _ => throw new Exception(uri.AbsolutePath),
        };
        return Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(result) }
        );
    }
}

sealed class FakePathFork : HttpMessageHandler
{
    public int Forks,
        Commits,
        PRs;

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken ct
    )
    {
        var url = request.RequestUri!;
        if (url.Host != "api.github.com")
            throw new Exception();
        var path = url.AbsolutePath;
        HttpResponseMessage Result(object data) =>
            new(HttpStatusCode.OK) { Content = JsonContent.Create(data) };
        if (path == "/user")
            return Result(new { login = "tester" });
        if (path == "/repos/tester/paths")
            return Forks == 0
                ? new(HttpStatusCode.NotFound)
                : Result(new { parent = new { full_name = "upstream/paths" } });
        if (path == "/repos/upstream/paths/forks" && request.Method == HttpMethod.Post)
        {
            Forks++;
            return Result(new { });
        }
        if (path == "/repos/tester/paths/branches")
            return Result(new[] { "main" });
        if (path == "/repos/upstream/paths/pulls")
        {
            if (request.Method == HttpMethod.Get)
                return Result(Array.Empty<string>());
            if (Commits != 1)
                throw new Exception("Missing proposal");
            PRs++;
            return Result(new { html_url = "mock-pr" });
        }
        if (path == "/repos/upstream/paths/git/ref/heads/main")
            return Result(new { @object = new { sha = "abc" } });
        if (path.StartsWith("/repos/tester/paths/git/ref/heads/paths/"))
            return new(HttpStatusCode.NotFound);
        if (path == "/repos/tester/paths/git/refs")
            return Result(new { });
        if (path.StartsWith("/repos/tester/paths/contents/proposals/"))
        {
            if (request.Method == HttpMethod.Get)
                return new(HttpStatusCode.NotFound);
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            var id = SaintCoinach.Paths.Review.Id(
                Convert.FromBase64String(body.GetProperty("content").GetString()!)
            );
            if (!path.EndsWith("/" + id + ".json") || body.GetProperty("branch").GetString() != "paths/" + id)
                throw new Exception("Wrong payload");
            Commits++;
            return Result(new { });
        }
        throw new Exception(path);
    }
}
