// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;

namespace Quorix.Markets;

/// <summary>The resolutions for a batch, plus claims that could not be handled and why (plain sentences).</summary>
public sealed record ResolutionBatch(IReadOnlyList<ClaimResolution> Resolutions, IReadOnlyList<ResolutionFailure> Failures);

/// <summary>A claim the service could not resolve at all, for example because its market has no resolver.</summary>
public sealed record ResolutionFailure(QxId ClaimId, string Message);
