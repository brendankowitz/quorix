// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Safety.Classification;

namespace Quorix.Safety.Fields;

/// <summary>What <see cref="FieldScan.Inspect"/> found in one field.</summary>
/// <param name="Problems">Why the field is refused, one message per rule it breaks (a confident classifier verdict included); never quotes the text.</param>
/// <param name="Canary">The canary item whose token the field echoes, or null.</param>
/// <param name="Uncertain">The risk of an uncertain classifier verdict on prose that broke no rule, or null; the caller decides whether that quarantines or refuses.</param>
public sealed record FieldScanResult(IReadOnlyList<string> Problems, CanaryItem? Canary, ContentRisk? Uncertain);
