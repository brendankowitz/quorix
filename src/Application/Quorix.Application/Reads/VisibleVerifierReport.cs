// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Resolution;

namespace Quorix.Application.Reads;

/// <summary>A trusted verifier's report that anyone may see, with its author as readers may see it.</summary>
public sealed record VisibleVerifierReport(AttestedReport Report, DateTimeOffset ReportedAt, PublicAuthor Author);
