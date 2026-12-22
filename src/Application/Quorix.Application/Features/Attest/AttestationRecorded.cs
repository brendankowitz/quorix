// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.Attest;

/// <summary>The caller's own attestation after the request. It says nothing about other attesters.</summary>
/// <param name="Claim">The claim.</param>
/// <param name="Action">What was asked.</param>
/// <param name="Created">True when this request stored something; false when it repeated what is stored.</param>
/// <param name="AttestedAt">When the first report was accepted.</param>
/// <param name="Corrections">Corrections stored.</param>
/// <param name="WithdrawnAt">When it was withdrawn, or null.</param>
public sealed record AttestationRecorded(NodeRef Claim, AttestAction Action, bool Created, DateTimeOffset AttestedAt, int Corrections, DateTimeOffset? WithdrawnAt);
