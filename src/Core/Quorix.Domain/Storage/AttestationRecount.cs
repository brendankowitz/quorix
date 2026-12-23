// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>What one step of a recount did (<see cref="IAttestationStore.RecountAsync"/>).</summary>
/// <param name="Read">The attesters counted, or the owners' tallies removed or checked, at most the limit asked for.</param>
/// <param name="Reports">The claim's number of reports once the recount is finished; null while another step must follow.</param>
public sealed record AttestationRecount(int Read, int? Reports);
