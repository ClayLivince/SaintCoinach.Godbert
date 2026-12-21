using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace SaintCoinach.Distribution;

public static class GitHubFork
{
    public static async Task<string> Ensure(HttpClient api, string repo, string login, CancellationToken ct)
    {
        var fork = login + "/" + repo.Split('/')[1];
        if (fork.Equals(repo, StringComparison.OrdinalIgnoreCase))
            return repo;
        async Task<bool> Exists()
        {
            using var response = await api.GetAsync("repos/" + fork, ct);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return false;
            response.EnsureSuccessStatusCode();
            var metadata = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            if (
                !metadata.TryGetProperty("parent", out var parent)
                || !string.Equals(
                    parent.GetProperty("full_name").GetString(),
                    repo,
                    StringComparison.OrdinalIgnoreCase
                )
            )
                throw new InvalidOperationException("Unrelated repository already exists: " + fork);
            return true;
        }
        if (await Exists())
            return fork;
        using var create = await api.PostAsJsonAsync(
            "repos/" + repo + "/forks",
            new { default_branch_only = false },
            ct
        );
        if (!create.IsSuccessStatusCode)
            throw new IOException(
                $"Cannot fork {repo} (GitHub {(int)create.StatusCode}). Check permissions or create a fork manually."
            );
        for (int i = 0; i < 25; i++)
        {
            if (await Exists())
            {
                using var branches = await api.GetAsync($"repos/{fork}/branches?per_page=1", ct);
                if (
                    branches.IsSuccessStatusCode
                    && (await branches.Content.ReadFromJsonAsync<JsonElement>(ct)).GetArrayLength() > 0
                )
                    return fork;
            }
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(3, i + 1)), ct);
        }
        throw new IOException("GitHub is still preparing your fork. Retry shortly.");
    }
}
