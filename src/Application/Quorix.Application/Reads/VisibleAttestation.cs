// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Resolution;

namespace Quorix.Application.Reads;

/// <summary>An attester's history on a claim, with the attester, who may be shown.</summary>
public sealed record VisibleAttestation(AttestationRecord Record, PublicAuthor Author);
