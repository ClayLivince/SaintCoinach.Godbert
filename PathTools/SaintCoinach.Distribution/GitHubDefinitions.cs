using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SaintCoinach.Distribution;

public sealed class GitHubDefinitions : IDisposable
{
    readonly HttpClient api;
    readonly string repo;
    readonly CancellationToken ct;
    const string Base = "v2";

    public GitHubDefinitions(
        string repository,
        CancellationToken token,
        HttpMessageHandler? handler = null,
        string? tokenValue = null
    )
    {
        if (!Regex.IsMatch(repository, @"\A[\w.-]+/[\w.-]+\z") || repository.Contains(".."))
            throw new ArgumentException("Use owner/repo");
        repo = repository;
        ct = token;
        api = handler == null ? new HttpClient() : new HttpClient(handler);
        api.BaseAddress = new Uri("https://api.github.com/");
        api.DefaultRequestHeaders.UserAgent.ParseAdd("Godbert/2");
        var credential = handler == null ? tokenValue : "test";
        if (string.IsNullOrEmpty(credential))
            throw new InvalidOperationException(
                "Enter a GitHub token in Workspace for definition collaboration"
            );
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", credential);
    }

    public void Dispose() => api.Dispose();

    async Task<JsonElement> Call(string url, object? body = null)
    {
        using var req = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, url);
        if (body != null)
            req.Content = JsonContent.Create(body);
        using var response = await api.SendAsync(req, ct);
        if (!response.IsSuccessStatusCode)
            throw new IOException($"GitHub {(int)response.StatusCode}: {url}");
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }

    static string Value(JsonElement obj, string key) =>
        obj.GetProperty(key).GetString() ?? throw new InvalidDataException(key);

    static string Blob(byte[] content) =>
        Convert.ToHexStringLower(
            SHA1.HashData([.. Encoding.ASCII.GetBytes($"blob {content.Length}\0"), .. content])
        );

    public async Task<string> Submit(Submission p, string baseline)
    {
        var login = Value(await Call("user"), "login");
        var fork = await GitHubFork.Ensure(api, repo, login, ct);
        var tip = await Call($"repos/{repo}/commits/{Base}");
        var parent = Value(tip, "sha");
        var treeSha = Value(tip.GetProperty("commit").GetProperty("tree"), "sha");
        var tree = await Call($"repos/{repo}/git/trees/{treeSha}?recursive=1");
        if (tree.GetProperty("truncated").GetBoolean())
            throw new IOException("Incomplete GitHub tree");
        var files = tree.GetProperty("tree")
            .EnumerateArray()
            .ToDictionary(x => Value(x, "path"), x => Value(x, "sha"));
        var entries = new List<object>();
        foreach (var c in p.Changes)
        {
            var path = "Definitions/" + c.File;
            var old = c.Before == null ? null : File.ReadAllBytes(Path.Combine(baseline, c.File));
            if (
                (old == null ? null : SignedFeed.Digest(old)) != c.Before
                || files.GetValueOrDefault(path) != (old == null ? null : Blob(old))
            )
                throw new IOException("Sync upstream before submitting " + path);
            entries.Add(
                new
                {
                    path,
                    mode = "100644",
                    type = "blob",
                    content = new UTF8Encoding(false, true).GetString(c.Content),
                }
            );
        }
        var prefix = $"repos/{fork}/git/";
        string branch = "definitions/" + SignedFeed.Digest(JsonSerializer.SerializeToUtf8Bytes(p))[..20];
        var prior = await Call($"repos/{repo}/pulls?state=open&head={login}:{branch}&base={Base}");
        if (prior.GetArrayLength() > 0)
            return Value(prior[0], "html_url");
        var created = await Call(prefix + "trees", new { base_tree = treeSha, tree = entries });
        var commit = await Call(
            prefix + "commits",
            new
            {
                message = p.Message,
                tree = Value(created, "sha"),
                parents = new[] { parent },
            }
        );
        await Call(prefix + "refs", new { @ref = "refs/heads/" + branch, sha = Value(commit, "sha") });
        return Value(
            await Call(
                $"repos/{repo}/pulls",
                new
                {
                    title = p.Message.Split('\n')[0],
                    head = login + ":" + branch,
                    @base = Base,
                    body = p.Message,
                }
            ),
            "html_url"
        );
    }

    public async Task<(Submission Proposal, string Sha)> Read(int number)
    {
        var url = $"repos/{repo}/pulls/{number}";
        var pr = await Call(url);
        if (Value(pr, "state") != "open" || Value(pr.GetProperty("base"), "ref") != Base)
            throw new IOException("Expected open v2 PR");
        var head = Value(pr.GetProperty("head"), "sha");
        var baseSha = Value(pr.GetProperty("base"), "sha");
        int count = pr.GetProperty("changed_files").GetInt32();
        if (count is < 1 or > 100)
            throw new IOException("Review up to 100 files at once");
        var files = await Call(url + "/files?per_page=100");
        if (files.GetArrayLength() != count)
            throw new IOException("Incomplete PR");
        List<Change> changes = [];
        foreach (var file in files.EnumerateArray())
        {
            var name = Value(file, "filename");
            var status = Value(file, "status");
            if (
                !name.StartsWith("Definitions/", StringComparison.Ordinal)
                || !DefinitionFeed.ValidName(name[12..])
                || status is not ("added" or "modified")
            )
                throw new InvalidDataException("Unsupported change: " + name);
            async Task<byte[]> Get(string sha)
            {
                var obj = await Call($"repos/{repo}/contents/{name}?ref={sha}");
                if (Value(obj, "type") != "file" || Value(obj, "encoding") != "base64")
                    throw new IOException(name);
                return Convert.FromBase64String(Value(obj, "content"));
            }
            var content = await Get(head);
            if (Blob(content) != Value(file, "sha"))
                throw new IOException("PR changed");
            changes.Add(
                new(name[12..], status == "added" ? null : SignedFeed.Digest(await Get(baseSha)), content)
            );
        }
        if (Value((await Call(url)).GetProperty("head"), "sha") != head)
            throw new IOException("Reload changed PR");
        return (new("PR-" + number, Value(pr, "title"), changes.ToArray()), head);
    }

    public async Task<string> Review(int number, string sha, bool approve, string reason)
    {
        string url = $"repos/{repo}/pulls/{number}";
        if (Value((await Call(url)).GetProperty("head"), "sha") != sha)
            throw new IOException("Reload changed PR");
        return Value(
            await Call(
                url + "/reviews",
                new
                {
                    commit_id = sha,
                    @event = approve ? "APPROVE" : "REQUEST_CHANGES",
                    body = reason,
                }
            ),
            "html_url"
        );
    }
}
