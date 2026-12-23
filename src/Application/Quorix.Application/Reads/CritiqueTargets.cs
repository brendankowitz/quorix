// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Reads;

/// <summary>What the target of a critique, or the critiques it answers, allow a reader to see of it.</summary>
public enum CritiqueTarget
{
    // In order from the mildest to the strictest, which the stricter of two is chosen by.

    /// <summary>The target is served with its text, so the critique's own rules decide alone.</summary>
    Shown,

    /// <summary>The target's text is withheld. The critique is served flagged, without its text.</summary>
    Withheld,

    /// <summary>
    /// The target reads as absent. The critique is not served, except to a caller that asks for it by its own ID, who
    /// gets it without its target and without its text.
    /// </summary>
    Hidden,
}

/// <summary>
/// The one rule for critiques, beside <see cref="ReadVisibility"/>: a critique can quote or name what it is about, so
/// it never shows more than its target does, and a reply never shows more than the critiques it answers. Every read that
/// serves a critique applies it as well as the critique's own visibility. A target, or a critique above, whose own row
/// or moderation does not read fails as damaged data, and the caller treats it as hidden. Damage elsewhere, such as in a
/// thesis's verdicts, does not count: it says nothing about what may be quoted. Scoped; not thread-safe.
/// </summary>
public sealed class CritiqueTargets(NodeReader reader, IContentStore content, ReadVisibility visibility)
{
    /// <summary>The most critiques above a reply that are checked. A reply with more above it is served without its text.</summary>
    public const int MaxParents = 10;

    /// <summary>
    /// The most critiques one request reads above the ones that replies answer directly, not counting those the caller
    /// supplied. A reply that needs more is served without its text, so naming many long threads cannot make one read
    /// unbounded. The critique a reply answers is always read, so a hidden one hides the reply whatever was read before.
    /// </summary>
    public const int MaxParentReads = 50;

    /// <summary>
    /// The most critiques checked above the ones that the replies of one list answer directly (<see cref="ParentLimit"/>).
    /// </summary>
    public const int MaxParentsPerList = 16;

    // Null for a critique that does not exist.
    private readonly Dictionary<QxId, Critique?> _read = [];
    private readonly HashSet<QxId> _unreadable = [];
    private int _parentReads;

    /// <summary>Critiques the caller has read, so looking for the parents of their replies does not read them again.</summary>
    public void Know(IEnumerable<Critique> critiques)
    {
        ArgumentNullException.ThrowIfNull(critiques);
        foreach (Critique critique in critiques)
        {
            _read[critique.Id] = critique;
        }
    }

    /// <summary>True when this request has looked the critique up already, as the parent of another one too, so <see cref="GetAsync"/> reads nothing.</summary>
    public bool IsLookedUp(QxId critiqueId) => _read.ContainsKey(critiqueId) || _unreadable.Contains(critiqueId);

    /// <summary>
    /// The critique, read once a request. One that is missing or damaged fails as damaged data, and fails again
    /// without a read when it is asked for again. A storage fault is not remembered.
    /// </summary>
    public async Task<Critique> GetAsync(QxId critiqueId, CancellationToken cancellationToken) =>
        await FindAsync(critiqueId, cancellationToken) ?? throw new InvalidDataException("The critique is missing.");

    // Null when there is none, which is not damage by itself: agents may cite an ID that was never published.
    private async Task<Critique?> FindAsync(QxId critiqueId, CancellationToken cancellationToken)
    {
        if (_read.TryGetValue(critiqueId, out Critique? known))
        {
            return known;
        }

        if (_unreadable.Contains(critiqueId))
        {
            throw new InvalidDataException("The critique was damaged when this request read it.");
        }

        try
        {
            Critique? critique = await content.GetCritiqueAsync(critiqueId, cancellationToken);
            _read[critiqueId] = critique;
            return critique;
        }
        catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
        {
            _unreadable.Add(critiqueId);
            throw;
        }
    }

    /// <summary>
    /// The rule for a reply from every critique above it, because each can quote the one it answers; shown when it is
    /// no reply. A caller that bounds its reads is asked before a parent is read (<paramref name="mayRead"/>) and before
    /// its author is looked up (<paramref name="mayReadAuthor"/>), and gets null when it refuses. A parent that is
    /// missing or damaged fails as damaged data.
    /// </summary>
    public Task<CritiqueTarget?> OfParentsAsync(Critique critique, CancellationToken cancellationToken, Func<bool>? mayRead = null, Func<QxId, bool>? mayReadAuthor = null)
    {
        ArgumentNullException.ThrowIfNull(critique);
        return WalkParentsAsync(critique, null, mayRead, mayReadAuthor, cancellationToken);
    }

    // With a limit, a reply that was not checked to the top is hidden; without one, its text is withheld.
    private async Task<CritiqueTarget?> WalkParentsAsync(Critique critique, ParentLimit? limit, Func<bool>? mayRead, Func<QxId, bool>? mayReadAuthor, CancellationToken cancellationToken)
    {
        CritiqueTarget found = CritiqueTarget.Shown;
        QxId? next = critique.InReplyTo;
        for (int above = 0; next is { } id; above++)
        {
            if (above == MaxParents)
            {
                return limit is null ? CritiqueTarget.Withheld : CritiqueTarget.Hidden;
            }

            if (limit is not null)
            {
                if (above > 0 && !limit.TryTake())
                {
                    return CritiqueTarget.Hidden;
                }
            }
            else if (!IsLookedUp(id))
            {
                if (mayRead?.Invoke() == false)
                {
                    return null;
                }

                if (above > 0 && _parentReads++ >= MaxParentReads)
                {
                    return CritiqueTarget.Withheld;
                }
            }

            Critique parent = await GetAsync(id, cancellationToken);
            if (mayReadAuthor?.Invoke(parent.AgentId) == false)
            {
                return null;
            }

            if (await visibility.AuthorAsync(parent.AgentId, cancellationToken) is not { } author)
            {
                return CritiqueTarget.Hidden;
            }

            if (await IsWithheldAsync(new NodeRef(NodeType.Critique, id), author, cancellationToken))
            {
                found = CritiqueTarget.Withheld;
            }

            next = parent.InReplyTo;
        }

        return found;
    }

    /// <summary>
    /// <see cref="NodeReader.GetVisibleAsync(NodeRef, CancellationToken)"/> for a caller that follows links, with each
    /// critique read once a request, as <see cref="GetAsync"/> does, and a thesis by the bounded read; null for one that is absent.
    /// </summary>
    public async Task<NodeSnapshot?> GetVisibleAsync(NodeRef node, CancellationToken cancellationToken)
    {
        if (node.Type != NodeType.Critique)
        {
            return await reader.GetVisibleAsync(node, null, cancellationToken, bounded: true);
        }

        if (await FindAsync(node.Id, cancellationToken) is not { } critique)
        {
            return null;
        }

        NodeSnapshot snapshot = new(node, critique.AgentId, critique.OwnerId, critique);
        return await reader.AuthorAsync(snapshot, cancellationToken) is null ? null : snapshot;
    }

    /// <summary>
    /// Both rules for <paramref name="critique"/>, the stricter one: what it is about and the critiques it answers, for a
    /// caller that follows links. A reply with critiques above it that <see cref="MaxParents"/> or the
    /// <paramref name="limit"/> of its list leaves unchecked is hidden: served flagged, it would tell that something above
    /// it may be hidden. A caller that has already read its target passes it as <paramref name="known"/>.
    /// </summary>
    public async Task<CritiqueTarget> OfAsync(Critique critique, NodeSnapshot? known, ParentLimit limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(critique);
        ArgumentNullException.ThrowIfNull(limit);
        NodeSnapshot? about = known is not null && known.Ref == critique.Target ? known : await reader.GetAsync(critique.Target, cancellationToken, bounded: true);
        CritiqueTarget target = about is null ? CritiqueTarget.Hidden : await OfAsync(about, cancellationToken);
        if (target == CritiqueTarget.Hidden)
        {
            return target;
        }

        CritiqueTarget parents = await WalkParentsAsync(critique, limit, null, null, cancellationToken) ?? CritiqueTarget.Hidden;
        return parents > target ? parents : target;
    }

    /// <summary>The rule for critiques of <paramref name="target"/>; a missing target is hidden.</summary>
    public async Task<CritiqueTarget> OfAsync(NodeRef target, CancellationToken cancellationToken) =>
        await reader.GetAsync(target, cancellationToken) is { } snapshot ? await OfAsync(snapshot, cancellationToken) : CritiqueTarget.Hidden;

    /// <summary><see cref="OfAsync(NodeRef, CancellationToken)"/> for a caller that has already read the target.</summary>
    public async Task<CritiqueTarget> OfAsync(NodeSnapshot target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (await reader.AuthorAsync(target, cancellationToken) is not { } author)
        {
            return CritiqueTarget.Hidden;
        }

        return await IsWithheldAsync(target.Ref, author, cancellationToken) ? CritiqueTarget.Withheld : CritiqueTarget.Shown;
    }

    /// <summary>
    /// Whether the text of a critique, of what one is about, or of a node in the graph is withheld. Unlike
    /// <see cref="ReadVisibility.IsWithheldAsync"/>, it reads the node's own history even when its author's quarantine
    /// already withholds the text, so a history that does not read always fails as damaged data. Every read of a
    /// critique uses this one, and combines it with the target's state only afterwards.
    /// </summary>
    public async Task<bool> IsWithheldAsync(NodeRef node, PublicAuthor author, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(author);
        bool quarantined = await visibility.IsQuarantinedAsync(node, cancellationToken);
        return quarantined || author.Quarantined;
    }
}

/// <summary>
/// Counts the critiques checked above the replies of one list: the links of one kind, or the evidence of one item. It
/// counts one whether or not the request has read it before, so what a list shows never depends on what else the page
/// read, and every page that shows the list shows the same.
/// </summary>
public sealed class ParentLimit
{
    private int _checked;

    /// <summary>Counts one more critique; false when the list has used up its places.</summary>
    public bool TryTake() => _checked++ < CritiqueTargets.MaxParentsPerList;
}
