// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Reads;

/// <summary>What the target of a critique allows a reader to see of the critique.</summary>
public enum CritiqueTarget
{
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
/// it never shows more than its target does. Every read that serves a critique applies it as well as the critique's
/// own visibility. A target whose own row or moderation does not read fails as damaged data, and the caller treats it as
/// hidden. Damage elsewhere, such as in a thesis's verdicts, does not count: it says nothing about what may be quoted.
/// </summary>
public sealed class CritiqueTargets(NodeReader reader, ReadVisibility visibility)
{
    /// <summary>The rule for critiques of <paramref name="target"/>; a missing target is hidden.</summary>
    public async Task<CritiqueTarget> OfAsync(NodeRef target, CancellationToken cancellationToken) =>
        await reader.GetAsync(target, cancellationToken) is { } snapshot ? await OfAsync(snapshot, cancellationToken) : CritiqueTarget.Hidden;

    /// <summary><see cref="OfAsync(NodeRef, CancellationToken)"/> for a caller that has already read the target.</summary>
    public async Task<CritiqueTarget> OfAsync(NodeSnapshot target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (await reader.VisibleAuthorAsync(target, cancellationToken) is not { } author)
        {
            return CritiqueTarget.Hidden;
        }

        return await IsWithheldAsync(target.Ref, author, cancellationToken) ? CritiqueTarget.Withheld : CritiqueTarget.Shown;
    }

    /// <summary>
    /// Whether the text of a critique, or of what one is about, is withheld. Unlike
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
