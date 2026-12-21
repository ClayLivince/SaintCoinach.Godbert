using System.Diagnostics;
using System.Text;

namespace SaintCoinach.Distribution;

// Only managed clones are updated. A supplied checkout is always read as-is.
public static class GitData
{
    static Task<string> Git(string cwd, CancellationToken ct, params string[] args) =>
        RunGit(cwd, ct, null, args);

    // Git writes progress to stderr, using carriage returns between updates. Keep
    // diagnostic messages for failures without including every percentage in the error.
    static async Task<string> ReadMessages(StreamReader reader, Action<int, int> report)
    {
        var messages = new StringBuilder();
        const string receiving = "Receiving objects:";
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (line.StartsWith(receiving, StringComparison.Ordinal))
            {
                int start = line.IndexOf('(');
                int end = line.IndexOf(')');
                if (start >= 0 && end > start)
                {
                    var counts = line[(start + 1)..end].Split('/');
                    if (
                        counts.Length == 2
                        && int.TryParse(counts[0], out int received)
                        && int.TryParse(counts[1], out int total)
                        && total > 0
                        && received >= 0
                        && received <= total
                    )
                    {
                        report(received, total);
                        continue;
                    }
                }
            }
            if (
                !line.Contains("% (", StringComparison.Ordinal)
                || line.StartsWith("fatal:", StringComparison.Ordinal)
                || line.StartsWith("error:", StringComparison.Ordinal)
            )
                messages.AppendLine(line);
        }
        return messages.ToString();
    }

    static async Task<string> RunGit(
        string cwd,
        CancellationToken ct,
        Action<int, int>? report,
        params string[] args
    )
    {
        var start = new ProcessStartInfo(
            GitRuntime.Find() ?? throw new FileNotFoundException("Install Git or use MinGit.")
        )
        {
            WorkingDirectory = cwd,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        foreach (
            var key in new[]
            {
                "GIT_DIR",
                "GIT_WORK_TREE",
                "GIT_INDEX_FILE",
                "GIT_COMMON_DIR",
                "GIT_OBJECT_DIRECTORY",
            }
        )
            start.Environment.Remove(key);
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GCM_INTERACTIVE"] = "never";
        foreach (
            var arg in new[]
            {
                "-c",
                "core.hooksPath=" + Path.Combine(cwd, ".git", "disabled-hooks"),
                "-c",
                "core.autocrlf=false",
                "-c",
                "protocol.ext.allow=never",
            }
        )
            start.ArgumentList.Add(arg);
        start.ArgumentList.Add(args[0]);
        if (report != null)
        {
            start.Environment["LC_ALL"] = "C";
            start.ArgumentList.Add("--progress");
            report(0, 0);
        }
        foreach (var argument in args.Skip(1))
            start.ArgumentList.Add(argument);
        using var p = Process.Start(start) ?? throw new IOException("Install Git to fetch data.");
        using var stop = ct.Register(() =>
        {
            try
            {
                p.Kill(true);
            }
            catch (InvalidOperationException) { }
        });
        var output = p.StandardOutput.ReadToEndAsync();
        var errors =
            report == null ? p.StandardError.ReadToEndAsync() : ReadMessages(p.StandardError, report);
        await p.WaitForExitAsync();
        ct.ThrowIfCancellationRequested();
        var diagnostics = await errors;
        if (p.ExitCode != 0)
            throw new IOException(diagnostics.Trim());
        return (await output).Trim();
    }

    public static async Task<string> Sync(
        string source,
        string root,
        CancellationToken ct,
        string? branch = null,
        Action<int, int>? report = null
    )
    {
        if (Path.IsPathFullyQualified(source))
        {
            if (!Directory.Exists(source))
                throw new DirectoryNotFoundException(source);
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        }
        if (
            !Uri.TryCreate(source, UriKind.Absolute, out var uri)
            || uri.Scheme != "https"
            || uri.UserInfo != ""
            || uri.Query != ""
            || uri.Fragment != ""
        )
            throw new ArgumentException(
                "Choose an absolute checkout path or an HTTPS Git URL without credentials."
            );
        Directory.CreateDirectory(root);
        var folder = Path.Combine(root, SignedFeed.Digest(Encoding.UTF8.GetBytes(source + "#" + branch)));
        using var guard = File.Open(
            folder + ".lock",
            FileMode.OpenOrCreate,
            FileAccess.Write,
            FileShare.None
        );
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var token = timeout.Token;
        if (!Directory.Exists(folder))
        {
            var tmp = folder + ".clone-" + Guid.NewGuid().ToString("N");
            try
            {
                var args = new List<string> { "clone", "--single-branch", "--no-tags" };
                if (branch != null)
                    args.AddRange(["--branch", branch]);
                args.AddRange(["--", source, tmp]);
                await RunGit(root, token, report, args.ToArray());
                Directory.Move(tmp, folder);
            }
            finally
            {
                if (Directory.Exists(tmp))
                    Directory.Delete(tmp, true);
            }
        }
        else
        {
            if (
                !Directory.Exists(Path.Combine(folder, ".git"))
                || await Git(folder, token, "config", "--get", "remote.origin.url") != source
                || (branch != null && await Git(folder, token, "branch", "--show-current") != branch)
            )
                throw new IOException("Unexpected checkout. Check the Git source.");
            if (await Git(folder, token, "status", "--porcelain") != "")
                throw new IOException("Local edits detected. Git update skipped: " + folder);
            var head = await Git(folder, token, "rev-parse", "HEAD");
            await RunGit(folder, token, report, "fetch", "--no-tags", "origin");
            var target = await Git(folder, token, "rev-parse", "@{upstream}");
            if (head != target)
            {
                if (await Git(folder, token, "merge-base", head, target) != head)
                    throw new IOException("Local branch diverged. Git update skipped: " + folder);
                await Git(folder, token, "merge", "--ff-only", target);
            }
        }
        if (branch == "v2")
            await RunGit(
                folder,
                token,
                report,
                "fetch",
                "--prune",
                "--no-tags",
                "origin",
                "+refs/heads/release/*:refs/remotes/origin/release/*"
            );
        return folder;
    }

    // Resolve a matching commit without checking out a branch over the user's files.
    public static async Task<string?> MatchDefinitions(
        string checkout,
        Func<string> signature,
        string cache,
        Action<string> validate,
        CancellationToken ct
    )
    {
        if (!Directory.Exists(Path.Combine(checkout, ".git")) && !File.Exists(Path.Combine(checkout, ".git")))
            return null;
        var refs = await Git(
            checkout,
            ct,
            "for-each-ref",
            "--sort=-committerdate",
            "--format=%(objectname) %(refname)",
            "refs/remotes/origin/release/",
            "refs/heads/release/"
        );
        if (refs.Length == 0)
            return null;
        string key = signature();
        foreach (var line in refs.Split('\n'))
        {
            var match = System.Text.RegularExpressions.Regex.Match(
                line.Trim(),
                @"^([0-9a-f]{40,64}) refs/(?:heads|remotes/origin)/release/([0-9a-f]{64})(?:-([0-9a-f]{12}))?$"
            );
            if (!match.Success || match.Groups[2].Value != key)
                continue;
            var commit = match.Groups[1].Value;
            if (!commit.StartsWith(match.Groups[3].Value, StringComparison.Ordinal))
                continue;
            Directory.CreateDirectory(cache);
            var folder = Path.Combine(cache, commit);
            var target = Path.Combine(folder, "Definitions");
            if (Directory.Exists(target))
            {
                validate(target);
                return target;
            }
            var tmp = folder + "." + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(tmp);
            try
            {
                var zip = tmp + ".zip";
                try
                {
                    await Git(
                        checkout,
                        ct,
                        "archive",
                        "--format=zip",
                        "--output=" + zip,
                        commit,
                        "Definitions"
                    );
                    using var archive = System.IO.Compression.ZipFile.OpenRead(zip);
                    long total = 0;
                    foreach (var entry in archive.Entries)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (
                            !entry.FullName.StartsWith("Definitions/", StringComparison.Ordinal)
                            || !DefinitionFeed.ValidName(entry.FullName[12..])
                        )
                            continue;
                        if (entry.Length > 4194304 || (total += entry.Length) > 67108864)
                            throw new InvalidDataException("Definition archive too large.");
                        var file = Path.Combine(tmp, entry.FullName);
                        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                        using var input = entry.Open();
                        using var output = File.Open(file, FileMode.CreateNew, FileAccess.Write);
                        input.CopyTo(output);
                    }
                }
                finally
                {
                    File.Delete(zip);
                }
                validate(Path.Combine(tmp, "Definitions"));
                try
                {
                    Directory.Move(tmp, folder);
                }
                catch (IOException) when (Directory.Exists(target))
                {
                    validate(target);
                }
                return target;
            }
            finally
            {
                if (Directory.Exists(tmp))
                    Directory.Delete(tmp, true);
            }
        }
        return null;
    }
}
