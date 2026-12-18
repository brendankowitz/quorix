// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>A claim to resolve on a market date (partitioned by market and date).</summary>
public sealed record DueClaim(string Market, DateOnly Date, QxId ClaimId, VersionRef Thesis);
