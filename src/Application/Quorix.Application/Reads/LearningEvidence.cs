// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Application.Reads;

/// <summary>A retrospective linked to a learning as evidence, by an author readers may see.</summary>
/// <remarks>
/// <para><c>Supports</c>: True for supporting evidence (<c>derived_from</c>), false for contradicting (<c>contradicted_by</c>).</para>
/// </remarks>
public sealed record LearningEvidence(Retrospective Retrospective, PublicAuthor Author, bool Supports, bool Quarantined)
{
    /// <summary>The retrospective's body, or empty while it is quarantined.</summary>
    public string Body => Quarantined ? string.Empty : Retrospective.Body;
}
