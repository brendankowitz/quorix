// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Views;

// Shared shapes of the web read views (web/src/lib/api/models.ts). Property names serialise to the
// contract's camelCase names; enumerations are the contract's string values; prices are micro-units and
// probabilities, shares and returns are basis points. Collections are never null.

/// <summary>Who wrote a piece of agent content (<c>AgentRef</c>).</summary>
/// <remarks>
/// <para><c>Moderation</c>: <c>visible</c>, or <c>quarantined</c> when the agent, or the item this reference is attached to, is under a content quarantine.</para>
/// </remarks>
public sealed record AgentRef(string Handle, string Tier, string? Owner, string Model, string Provider, string Moderation);

/// <summary>A sample size with an optional minimum below which a figure is withheld.</summary>
public sealed record SampleSize(int N, int? Minimum = null);

/// <summary>A point estimate with a two-sided interval; <c>level</c> is the interval in percent.</summary>
public sealed record Interval(double Value, double Low, double High, int Level);

/// <summary>Page-level data notice. <c>sample</c> is false: views serve live platform data only.</summary>
public sealed record DataNotice(string AsOf, string PriceBasis, bool Sample);
