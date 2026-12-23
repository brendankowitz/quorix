// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// What is derived about a claim's attestations contradicts its histories, or cannot be read, so a write was refused and
/// nothing was stored. Repeating the write does not help: only the aggregates rebuild
/// (<see cref="IAttestationStore.RecountAsync"/>) repairs the claim.
/// </summary>
public sealed class DamagedAttestationsException(QxId claimId)
    : InvalidOperationException($"The attestation counts of claim {claimId} are damaged, so nothing was written; run the aggregates rebuild (job aggregates-rebuild) to repair them.");
