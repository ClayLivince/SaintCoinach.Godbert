using System.Security.Cryptography;
using SaintCoinach.Definitions;
using SaintCoinach.Distribution;

if (args is ["verify", var source])
{
    DefinitionFeed.ReadTree(source);
    Console.WriteLine($"Validated {ReleaseValidation.Validate(source)} definitions");
}
else if (args is ["publish", var folder, var output, var sequence, var revision])
{
    var pem =
        Environment.GetEnvironmentVariable("DEFINITIONS_SIGNING_PEM")
        ?? throw new Exception("Missing signing key");
    var pub =
        Environment.GetEnvironmentVariable("DEFINITIONS_PUBLIC_PEM")
        ?? throw new Exception("Missing public key");
    var feed = new DefinitionFeed(
        Path.GetFullPath(output),
        pub,
        Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")),
        path => ReleaseValidation.Validate(path)
    );
    var release = feed.Publish(folder, pem, revision, long.Parse(sequence));
    if ((await feed.Update()).Sequence != release.Sequence)
        throw new CryptographicException();
    Console.WriteLine($"Signed and reinstalled v{release.Sequence}");
}
else
    throw new ArgumentException("verify DIRECTORY | publish DIRECTORY OUTPUT SEQUENCE REVISION");
