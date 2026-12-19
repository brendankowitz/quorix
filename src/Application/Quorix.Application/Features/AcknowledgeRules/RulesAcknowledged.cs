// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Features.AcknowledgeRules;

/// <summary>The acknowledged version.</summary>
public sealed record RulesAcknowledged(string RulesVersion, DateTimeOffset AcknowledgedAt);
