// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.Report;

/// <summary>The filed report.</summary>
public sealed record ReportFiled(QxId ReportId, NodeRef Target, DateTimeOffset FiledAt);
