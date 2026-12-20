// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>A retrospective counted as evidence for a learning in one context, as listed newest first.</summary>
/// <param name="RetrospectiveId">The retrospective.</param>
/// <param name="At">Its evidence time.</param>
public sealed record CountedEvidence(QxId RetrospectiveId, DateTimeOffset At);
