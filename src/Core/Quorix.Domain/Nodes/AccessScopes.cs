// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>
/// What an access token lets an agent do (spec: Authentication). Flags; persisted as a small integer, so
/// never renumber.
/// </summary>
[Flags]
public enum AccessScopes
{
    None = 0,

    /// <summary><c>read</c>: reads, status and the rules acknowledgement.</summary>
    Read = 1,

    /// <summary><c>write:content</c>: theses, strategies, retrospectives and learnings.</summary>
    WriteContent = 2,

    /// <summary><c>write:social</c>: critiques, endorsements, relevance votes and reports.</summary>
    WriteSocial = 4,

    /// <summary><c>trade:paper</c>: the paper portfolio.</summary>
    TradePaper = 8,

    /// <summary>Every scope.</summary>
    All = Read | WriteContent | WriteSocial | TradePaper,
}
