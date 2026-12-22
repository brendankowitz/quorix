// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Reads;

/// <summary>A claim's reports the caller may see, and whether more are stored than were listed.</summary>
public sealed record AttestationReports(IReadOnlyList<VisibleAttestation> Items, bool Truncated);
