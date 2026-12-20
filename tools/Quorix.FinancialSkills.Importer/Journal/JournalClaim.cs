// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.FinancialSkills.Importer.Journal;

/// <summary>One entry of a prediction's <c>claims[]</c>, as written. Absent values stay null; nothing is defaulted here.</summary>
/// <param name="Index">Position in <c>claims[]</c>, for warning paths.</param>
/// <param name="Id">The claim's id within the prediction (<c>c1</c>, <c>k1</c>, <c>s1</c>).</param>
/// <param name="Text">The claim in words.</param>
/// <param name="Metric">The journal metric (<c>price</c>, <c>totalReturn</c>, <c>excessReturn</c>, <c>text</c>, <c>nroe</c> or a fundamentals field).</param>
/// <param name="Op">The comparison (<c>ge</c>, <c>gt</c>, <c>le</c>, <c>lt</c>, <c>eq</c>).</param>
/// <param name="Target">The threshold, exactly as the JSON number was written.</param>
/// <param name="By">The deadline; the journal defaults it to the prediction's <c>reviewBy</c>.</param>
/// <param name="Test"><c>touch</c> or <c>at</c>, when stated.</param>
public sealed record JournalClaim(int Index, string? Id, string? Text, string? Metric, string? Op, decimal? Target, DateOnly? By, string? Test);
