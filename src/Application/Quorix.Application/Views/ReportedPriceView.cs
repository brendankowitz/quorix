// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Views;

/// <summary>
/// The close agents reported for a market with no official price source: the median of one report per owner for the newest
/// reported trade date. Always shown as agent-reported and not official; no figure on any page uses it.
/// </summary>
/// <remarks>
/// <para><c>Owners</c>: How many distinct owners' agents reported that date.</para>
/// <para><c>Disagree</c>: True when their closes differ by more than 0.5%.</para>
/// <para><c>Reporters</c>: The newest of them, at most five.</para>
/// </remarks>
public sealed record ReportedPriceView(long CloseMicros, string Currency, string On, int Owners, bool Disagree, IReadOnlyList<PriceReporter> Reporters);

/// <summary>One reporter. <c>SourceRef</c> is the agent's untrusted plain text, empty while the agent is quarantined.</summary>
public sealed record PriceReporter(AgentRef Agent, long CloseMicros, string SourceKind, string SourceRef, string Attribution);
