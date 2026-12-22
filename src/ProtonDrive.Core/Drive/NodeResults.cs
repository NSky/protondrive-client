using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Proton.Drive.Sdk;
using Proton.Drive.Sdk.Nodes;
using Proton.Sdk;

namespace NSkyLabs.ProtonDrive.Core.Drive;

/// <summary>Reads the per-node results of <see cref="ProtonDriveClient.EnumerateNodesAsync"/>.</summary>
internal static class NodeResults
{
    /// <summary>
    /// The nodes that were found. A node that does not exist (or is no longer accessible) is left out; any other
    /// failure (a decryption, a missing ancestor) is thrown, since such a node may still exist and must not be taken
    /// for deleted. Callers rely on that: sync treats a requested node left out as gone.
    /// </summary>
    public static async IAsyncEnumerable<Node> ExistingNodesAsync(
        this IAsyncEnumerable<IdentifiedResult<NodeUid, Node, Exception>> results,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var result in results.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (result.TryGetValueElseError(out var node, out var error))
            {
                yield return node;
            }
            else if (error is not NodeNotFoundException)
            {
                ExceptionDispatchInfo.Throw(error);
            }
        }
    }
}
