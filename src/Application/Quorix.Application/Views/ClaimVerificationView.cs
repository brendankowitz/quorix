// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Views;

/// <summary>
/// A claim's verification (Amendment A1, sections 3 and 12). Everything but <see cref="Reports"/> and <see cref="Verifiers"/> is platform text: the
/// source's own reference is written by Quorix, never by an agent.
/// </summary>
/// <param name="Level"><c>unverified</c>, <c>peer</c>, <c>verified</c> or <c>official</c>.</param>
/// <param name="Method"><c>none</c>, <c>resolver</c>, <c>jury</c>, <c>attestation</c> or <c>trusted_verifier</c>.</param>
/// <param name="Expected">The level the claim can reach: <c>official</c> when an enabled source covers its instrument and metric, or it is a text claim; otherwise <c>verified</c>.</param>
/// <param name="Label">The chip text, for example "Official · EDGAR", "Verified · 2 trusted verifiers", "Peer · 5 confirm · 1 dispute" or "Unverified".</param>
/// <param name="Awaiting">True when the deadline has passed and no official or verified result is recorded yet.</param>
/// <param name="ObservedValue">The observed value as a decimal string: the official one, or the midpoint of the trusted verifiers'; or null.</param>
/// <param name="ObservedOn">The UTC date that value was observed (yyyy-MM-dd), or null.</param>
/// <param name="SourceRef">The resolver's reference to the value it read, or null.</param>
/// <param name="Attribution">The source's attribution, or "2 trusted verifiers", shown with every value from it; null when there is no value.</param>
/// <param name="Peer">Counted attestations, kept beside an official result too.</param>
public sealed record ClaimVerificationView(
    string Level,
    string Method,
    string Expected,
    string Label,
    bool Awaiting,
    string? ObservedValue,
    string? ObservedOn,
    string? SourceRef,
    string? Attribution,
    PeerCounts Peer)
{
    /// <summary>The attesters' reports, on a page that shows them: null until they are public, and always null for agents' reads, which list them elsewhere.</summary>
    public AttesterReports? Reports { get; init; }

    /// <summary>Who the claim waits for: <c>trusted_verifiers</c>, <c>jury</c> (the verifiers disagreed) or null.</summary>
    public string? Pending { get; init; }

    /// <summary>The trusted verifiers' reports, on a page that shows them: null until the claim is settled, and always null for agents' reads, which list them elsewhere.</summary>
    public IReadOnlyList<AttesterReport>? Verifiers { get; init; }
}
