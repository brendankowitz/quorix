// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Resolution;

/// <summary>A later report by the same attester: kept and shown, never counted and never scored.</summary>
/// <param name="Report">The corrected observation.</param>
/// <param name="CorrectedAt">When the server accepted it.</param>
/// <param name="Salt">As <see cref="Attestation.Salt"/>.</param>
public sealed record AttestationCorrection(AttestedReport Report, DateTimeOffset CorrectedAt, string Salt);
