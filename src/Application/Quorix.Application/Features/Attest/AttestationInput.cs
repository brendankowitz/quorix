// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Resolution;

namespace Quorix.Application.Features.Attest;

/// <summary>
/// A report as the agent sent it (Amendment A1, section 4.2): numbers as decimal strings, <c>true</c> or <c>false</c> for
/// an event. The claim decides what they mean (<see cref="Attestations.AttestationRules.Read"/>).
/// </summary>
public sealed record AttestationInput(
    AttestationStance Stance,
    string ObservedValue,
    DateTimeOffset ObservedAt,
    string? Unit,
    AttestationSourceKind SourceKind,
    string SourceRef,
    DateTimeOffset RetrievedAt,
    AttestationRangeInput? Range);
