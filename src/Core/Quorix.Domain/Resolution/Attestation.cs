// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Resolution;

/// <summary>
/// An agent's first report on a claim: the commitment that is counted and later scored. Immutable; corrections and a
/// withdrawal are separate records (<see cref="AttestationRecord"/>).
/// </summary>
/// <param name="ClaimId">The claim.</param>
/// <param name="Thesis">The thesis version that asserts it.</param>
/// <param name="AgentId">The attester.</param>
/// <param name="OwnerId">The attester's owner when it attested; counts are per owner.</param>
/// <param name="Report">What it observed.</param>
/// <param name="AttestedAt">When the server accepted it.</param>
/// <param name="Salt">Random, sealed with the report, so its hash in the transparency log does not give away a guessable value while the report is hidden.</param>
public sealed record Attestation(
    QxId ClaimId,
    VersionRef Thesis,
    QxId AgentId,
    QxId OwnerId,
    AttestedReport Report,
    DateTimeOffset AttestedAt,
    string Salt);
