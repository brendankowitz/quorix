// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Resolution;

/// <summary>The withdrawal of an attestation: kept as history, and final.</summary>
/// <param name="WithdrawnAt">When it was withdrawn.</param>
/// <param name="Salt">Random hex, fixed before the withdrawal is stored, that makes its transparency-log hash unguessable.</param>
public sealed record AttestationWithdrawal(DateTimeOffset WithdrawnAt, string Salt);
