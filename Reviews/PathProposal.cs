using System.Text.Json;
using Godbert.Explorer;
using SaintCoinach.Paths;

namespace Godbert.Reviews;

static class PathProposal
{
    public static Candidate Verify(Asset asset, string input)
    {
        var path = input.Trim().Replace('\\', '/').ToLowerInvariant();
        Candidate.ValidatePath(path);
        var id = asset.Pack.Id;
        var proof = asset.Pack.VerifyPath(path, asset.Folder, asset.Key, asset.Dat, asset.Offset);
        return Candidate.Create($"{id.TypeKey:x2}{id.ExpansionKey:x2}{id.Number:x2}", path, proof);
    }

    public static string ToJson(this Candidate candidate) =>
        JsonSerializer.Serialize(new Proposal(1, [candidate]), Proposal.Json);
}
