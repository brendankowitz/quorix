// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Logging;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Reads;

/// <summary>
/// The one rule for the evidence public views list: evidence that points to a Quorix node readers may not see is left
/// out, without a mark or a count, whether that node is hidden, missing, cannot be read or is not stored on its own (a
/// claim), or is a critique of such a node or a reply to such a critique, because a critique can name what it is about
/// and what it answers. A node whose text is withheld, for its own state or for what it is about, is served flagged, so
/// evidence may still point to it. The caller withholds the whole list while its own item is withheld. Costs the reads of each node cited, at most
/// <see cref="Quorix.Domain.Content.ContentLimits.MaxEvidencePerObject"/> an item. Scoped; not thread-safe.
/// </summary>
public sealed partial class PublicEvidence(CritiqueTargets critiqueTargets, ReadVisibility visibility, ILogger<PublicEvidence> logger)
{
    /// <summary>The evidence readers may see, in its order, with the node it points to when it points to one.</summary>
    public async Task<IReadOnlyList<(Evidence Evidence, NodeRef? Node)>> ShownAsync(IEnumerable<Evidence> cited, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cited);
        List<(Evidence, NodeRef?)> shown = [];
        ParentLimit limit = new();
        foreach (Evidence evidence in cited)
        {
            if (evidence.Kind != EvidenceKind.Node)
            {
                shown.Add((evidence, null));
            }
            else if (NodeRef.TryParse(evidence.Ref, out NodeRef node) && await IsShownAsync(node, limit, cancellationToken))
            {
                shown.Add((evidence, node));
            }
        }

        return shown;
    }

    // A storage fault goes on to the caller.
    private async Task<bool> IsShownAsync(NodeRef node, ParentLimit limit, CancellationToken cancellationToken)
    {
        try
        {
            if (await critiqueTargets.GetVisibleAsync(node, cancellationToken) is not { } snapshot
                || (snapshot.Node is Critique critique && await critiqueTargets.OfAsync(critique, null, limit, cancellationToken) == CritiqueTarget.Hidden))
            {
                return false;
            }

            // A quarantined node may be pointed to. This finds one whose own history is too long to read.
            await visibility.IsQuarantinedAsync(node, cancellationToken);
            return true;
        }
        catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
        {
            LogUnreadable(logger, node.ToString(), exception.GetType().Name);
            return false;
        }
    }

    // The kind of failure only: a message may hold the author's text.
    [LoggerMessage(EventId = 3140, Level = LogLevel.Error, Message = "Evidence: {Node} cannot be read ({Failure}); the evidence that points to it is left out.")]
    private static partial void LogUnreadable(ILogger logger, string node, string failure);
}
