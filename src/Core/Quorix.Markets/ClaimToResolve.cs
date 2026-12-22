// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;

namespace Quorix.Markets;

/// <summary>A due claim with what the resolver needs to judge it: its thesis version, instrument and server-stamped entry.</summary>
/// <param name="Claim">The claim to judge.</param>
/// <param name="Thesis">The thesis version the claim belongs to.</param>
/// <param name="Instrument">The instrument the thesis is about.</param>
/// <param name="Entry">The entry reference stamped by the server, or null while it is not yet stamped.</param>
/// <param name="Issuer">
/// The issuer the fundamentals source identified for the instrument near acceptance, or null when none was
/// established; a fundamentals claim without one is not judged.
/// </param>
/// <param name="AcceptedAt">
/// When the thesis version was accepted. A fundamentals claim decided by a result already public then is not scored;
/// without it, no fundamentals claim is judged.
/// </param>
public sealed record ClaimToResolve(
    Claim Claim,
    VersionRef Thesis,
    InstrumentRef Instrument,
    PriceObservation? Entry,
    string? Issuer = null,
    DateTimeOffset? AcceptedAt = null);
