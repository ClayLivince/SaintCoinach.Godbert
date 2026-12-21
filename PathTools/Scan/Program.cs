using SaintCoinach.Paths;

if (args is ["--languages", var source, var baselineRoot, var reviewRoot])
{
    var catalog = PathFeed.FromCheckout(baselineRoot) with
    {
        LocalApprovals = Path.Combine(reviewRoot, "approved"),
    };
    Console.WriteLine(LanguageScan.Run(source, reviewRoot, catalog, Console.WriteLine, default));
}
else if (args is ["--reslogger", _, _, _] or ["--reslogger", _, _, _, _])
{
    var baseline = PathFeed.FromCheckout(args[2]);
    try
    {
        Console.WriteLine(
            args.Length == 4
                ? await PathImport.Download(args[1], args[3], baseline, Console.WriteLine, default)
                : PathImport.Import(
                    args[1],
                    args[3],
                    baseline,
                    PathImport.Lines(
                        args[4],
                        args[4].EndsWith(".gz", StringComparison.OrdinalIgnoreCase),
                        default
                    ),
                    Console.WriteLine,
                    default
                )
        );
    }
    catch (Exception e)
        when (e is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
    {
        Console.Error.WriteLine("Path import failed: " + e.Message);
        Environment.ExitCode = 1;
    }
}
else if (args is ["--recheck-scan", var root, var client, var game])
{
    var feed = new PathFeed(
        Path.Combine(root, "feed"),
        File.ReadAllText(Path.Combine(root, "public.pem")),
        Path.Combine(root, "cache")
    );
    if (feed.Installed() == null)
        throw new InvalidOperationException("Install the signed baseline first");
    Console.WriteLine(AutomaticReview.Recheck(game, root, client, feed));
}
else
    ClientScanner.Run(args, Console.WriteLine);
