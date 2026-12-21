using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SaintCoinach.Paths;

public static class Review
{
    public static string Id(byte[] bytes)
    {
        var p = Proposal.Parse(bytes);
        var canonical = p.Paths.Select(c => c.Pack + " " + c.Path).Order(StringComparer.Ordinal);
        return PathFeed.Digest(System.Text.Encoding.ASCII.GetBytes(string.Join("\n", canonical)));
    }

    public static int StageScan(string root, string proposals, CancellationToken token)
    {
        var seen = new HashSet<(string, string)>();
        foreach (var dir in new[] { "queue", "approved", "rejected" })
        {
            var folder = Path.Combine(root, dir);
            if (!Directory.Exists(folder))
                continue;
            foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
            {
                token.ThrowIfCancellationRequested();
                foreach (var c in Proposal.Parse(File.ReadAllBytes(file)).Paths)
                    seen.Add((c.Pack, c.Path));
            }
        }
        int count = 0;
        foreach (var file in Directory.EnumerateFiles(proposals, "*.json"))
        {
            token.ThrowIfCancellationRequested();
            var p = Proposal.Parse(File.ReadAllBytes(file));
            var fresh = p.Paths.Where(c => seen.Add((c.Pack, c.Path))).ToArray();
            if (fresh.Length == 0)
                continue;
            Stage(root, JsonSerializer.SerializeToUtf8Bytes(new Proposal(1, fresh), Proposal.Json));
            count++;
        }
        return count;
    }

    public static string Stage(string root, byte[] bytes)
    {
        var id = Id(bytes);
        string queue = Path.Combine(root, "queue");
        Directory.CreateDirectory(queue);
        foreach (var folder in new[] { "queue", "approved", "rejected" })
            if (File.Exists(Path.Combine(root, folder, id + ".json")))
                return folder + "/" + id;
        var temp = Path.Combine(queue, Guid.NewGuid() + ".tmp");
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, Path.Combine(queue, id + ".json"));
        }
        finally
        {
            File.Delete(temp);
        }
        return "queue/" + id;
    }

    public static void Decide(
        string root,
        string id,
        bool approve,
        string reason,
        string? expectedHash = null
    )
    {
        if (!Regex.IsMatch(id, @"\A[0-9a-f]{64}\z") || string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("Review ID and reason required");
        var file = Path.Combine(root, "queue", id + ".json");
        string target = approve ? "approved" : "rejected";
        Directory.CreateDirectory(Path.Combine(root, target));
        using var input = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Delete);
        if (input.Length > 1048576)
            throw new InvalidDataException("Proposal too large");
        var bytes = new byte[input.Length];
        input.ReadExactly(bytes);
        if (Id(bytes) != id || expectedHash != null && PathFeed.Digest(bytes) != expectedHash)
            throw new InvalidDataException("Proposal changed");
        var dest = Path.Combine(root, target, id + ".json");
        using (var output = File.Open(dest, FileMode.CreateNew))
            output.Write(bytes);
        File.AppendAllText(
            Path.Combine(root, "reviews.ndjson"),
            JsonSerializer.Serialize(
                new
                {
                    id,
                    target,
                    reason,
                    utc = DateTimeOffset.UtcNow,
                    sha256 = PathFeed.Digest(bytes),
                }
            ) + "\n"
        );
        File.Delete(file);
    }

    // The token is read on demand. Never put it in settings, a URL or command arguments.
    public static async Task<string> Submit(
        string repo,
        byte[] bytes,
        CancellationToken ct,
        string? token = null,
        HttpMessageHandler? handler = null
    )
    {
        string id = Id(bytes);
        if (!Regex.IsMatch(repo, @"\A[\w.-]+/[\w.-]+\z") || repo.Contains(".."))
            throw new ArgumentException("Use owner/repository");
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("Enter a GitHub token in Workspace > GitHub PRs.");
        using var api = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = new Uri("https://api.github.com/"),
        };
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        api.DefaultRequestHeaders.UserAgent.ParseAdd("SaintCoinach.Paths/1.0");
        async Task<JsonElement> Call(HttpMethod method, string url, object? body = null)
        {
            using var req = new HttpRequestMessage(method, url);
            if (body != null)
                req.Content = JsonContent.Create(body);
            using var res = await api.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode)
                throw new IOException(
                    $"GitHub {(int)res.StatusCode} at {url}. Check repository access, fork and existing proposals."
                );
            return await res.Content.ReadFromJsonAsync<JsonElement>(ct);
        }
        string login = (await Call(HttpMethod.Get, "user")).GetProperty("login").GetString()!;
        var fork = await SaintCoinach.Distribution.GitHubFork.Ensure(api, repo, login, ct);
        string branch = "paths/" + id;
        var existing = await Call(HttpMethod.Get, $"repos/{repo}/pulls?state=all&head={login}:{branch}");
        if (existing.GetArrayLength() > 0)
            return existing[0].GetProperty("html_url").GetString()!;
        var head = await Call(HttpMethod.Get, "repos/" + repo + "/git/ref/heads/main");
        string sha = head.GetProperty("object").GetProperty("sha").GetString()!;
        string title = "Review " + Proposal.Parse(bytes).Paths.Length + " path(s) " + id[..10];
        string reference = $"repos/{fork}/git/ref/heads/{branch}";
        using var check = await api.GetAsync(reference, ct);
        if (check.StatusCode == System.Net.HttpStatusCode.NotFound)
            await Call(HttpMethod.Post, $"repos/{fork}/git/refs", new { @ref = "refs/heads/" + branch, sha });
        else
            check.EnsureSuccessStatusCode();
        string file = $"repos/{fork}/contents/proposals/{id}.json";
        using var prior = await api.GetAsync(file + "?ref=" + Uri.EscapeDataString(branch), ct);
        if (prior.StatusCode == System.Net.HttpStatusCode.NotFound)
            await Call(
                HttpMethod.Put,
                file,
                new
                {
                    message = title,
                    branch,
                    content = Convert.ToBase64String(bytes),
                }
            );
        else
        {
            prior.EnsureSuccessStatusCode();
            var stored = await prior.Content.ReadFromJsonAsync<JsonElement>(ct);
            if (Id(Convert.FromBase64String(stored.GetProperty("content").GetString()!)) != id)
                throw new InvalidDataException("Unexpected file on the existing submission branch.");
        }
        var pr = await Call(
            HttpMethod.Post,
            $"repos/{repo}/pulls",
            new
            {
                title,
                head = login + ":" + branch,
                @base = "main",
            }
        );
        return pr.GetProperty("html_url").GetString()!;
    }
}
