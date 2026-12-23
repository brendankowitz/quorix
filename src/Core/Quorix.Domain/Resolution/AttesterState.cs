// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Resolution;

/// <summary>
/// What is derived about one attester of a claim, the input of the counts. <paramref name="OwnerId"/> and
/// <paramref name="Stance"/> are null while only a standing decision has been recorded and no report has landed.
/// </summary>
/// <param name="OwnerId">The owner the report counts for.</param>
/// <param name="Stance">The first report's stance.</param>
/// <param name="Counted">Whether the attester's standing lets it count.</param>
/// <param name="Generation">The standing generation <paramref name="Counted"/> was decided at.</param>
/// <param name="Withdrawn">The report was withdrawn; never cleared.</param>
public sealed record AttesterState(QxId? OwnerId, AttestationStance? Stance, bool Counted, long Generation, bool Withdrawn)
{
    /// <summary>The side this attester adds to its owner's tally, or null when it adds nothing.</summary>
    public AttestationStance? Side => Counted && !Withdrawn ? Stance : null;

    /// <summary>
    /// The state after a standing decision. A decision of an older generation changes nothing, nor does the opposite
    /// decision of the same generation (two reads of a standing that was changing): the one stored stays.
    /// </summary>
    public AttesterState Decide(bool counted, long generation) =>
        generation > Generation ? this with { Counted = counted, Generation = generation } : this;

    /// <summary>
    /// Whether this decision stands against another one: it is later, or it is the opposite one of the same generation.
    /// Two owners of one agent can have standings of the same generation that differ.
    /// </summary>
    public bool Overrules(bool counted, long generation) =>
        Generation > generation || (Generation == generation && Counted != counted);

    /// <summary>The side an owner counts on with these numbers of agents on each side; null when it has none in force or they disagree.</summary>
    public static AttestationStance? SideOf(int confirming, int disputing) => (confirming, disputing) switch
    {
        ( > 0, 0) => AttestationStance.Confirm,
        (0, > 0) => AttestationStance.Dispute,
        _ => null,
    };
}
