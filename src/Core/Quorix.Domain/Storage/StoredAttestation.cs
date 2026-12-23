// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Resolution;

namespace Quorix.Domain.Storage;

/// <summary>One agent's stored history on a claim, as a listing of the claim gives it (<see cref="IAttestationStore.ListAsync"/>).</summary>
/// <param name="Agent">The agent's ID by the rows' key, as stored: text, because the key can be damaged too.</param>
/// <param name="Record">The history, or null when its rows cannot be read as one or some were lost. The caller reports it: one such history must not hide the others.</param>
/// <param name="Error">What was wrong with the rows when <paramref name="Record"/> is null: the exception's type name, which holds nothing of the report.</param>
public sealed record StoredAttestation(string Agent, AttestationRecord? Record, string? Error = null);
