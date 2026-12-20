// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json.Nodes;

namespace Quorix.FinancialSkills.Importer.Publishing;

/// <summary>One planned write's outcome. <paramref name="Problem"/> is the server's problem document for a refusal.</summary>
public sealed record ItemResult(string Key, ItemOutcome Outcome, string? Node, string? Message, JsonObject? Problem);
