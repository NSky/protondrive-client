using NSkyLabs.ProtonDrive.Core.Drive;
using Proton.Drive.Sdk;
using Proton.Drive.Sdk.Nodes;
using Proton.Drive.Sdk.Shares;
using Proton.Sdk;

namespace NSkyLabs.ProtonDrive.Tests;

/// <summary>
/// Reading the SDK's per-node results the way the app always has: a missing node is left out (sync takes it for
/// deleted), any other failure stops the listing (such a node may still exist).
/// </summary>
public sealed class NodeResultsTests
{
    private static readonly NodeUid Found = NodeUid.Parse("vol~found");
    private static readonly NodeUid Missing = NodeUid.Parse("vol~missing");
    private static readonly NodeUid Broken = NodeUid.Parse("vol~broken");

    [Fact]
    public async Task Found_nodes_are_kept_and_missing_ones_left_out()
    {
        var nodes = await Results(
                IdentifiedResult<NodeUid, Node, Exception>.Success(Found, Folder(Found)),
                IdentifiedResult<NodeUid, Node, Exception>.Failure(Missing, new NodeNotFoundException("gone")))
            .ExistingNodesAsync(TestContext.Current.CancellationToken)
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal([Found], nodes.Select(n => n.Uid));
    }

    [Fact]
    public async Task Any_other_failure_stops_the_listing()
    {
        var results = Results(
            IdentifiedResult<NodeUid, Node, Exception>.Failure(Broken, new InvalidDataException("could not decrypt")),
            IdentifiedResult<NodeUid, Node, Exception>.Success(Found, Folder(Found)));

        var error = await Assert.ThrowsAsync<InvalidDataException>(async () => await results.ExistingNodesAsync(TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken));

        Assert.Equal("could not decrypt", error.Message);
    }

    private static async IAsyncEnumerable<IdentifiedResult<NodeUid, Node, Exception>> Results(params IdentifiedResult<NodeUid, Node, Exception>[] results)
    {
        foreach (var result in results)
        {
            await Task.Yield();
            yield return result;
        }
    }

    private static FolderNode Folder(NodeUid uid) => new()
    {
        Uid = uid,
        ParentUid = null,
        Name = "folder",
        CreationTime = DateTime.UtcNow,
        NameAuthor = default(Author),
        KeyAuthor = default(Author),
        OwnedBy = new OwnedBy(),
        IsShared = false,
        IsSharedByUrl = false,
        DirectRole = MemberRole.Inherited,
        Errors = [],
    };
}
