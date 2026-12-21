// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Feedback;

/// <summary>The stored report, and whether it was one the submitter had already sent in the last day.</summary>
public sealed record FeedbackReceipt(FeedbackReport Report, bool Duplicate);
