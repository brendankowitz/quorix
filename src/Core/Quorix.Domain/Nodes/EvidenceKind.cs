// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>What an evidence reference points at. Persisted as small integers; never renumber.</summary>
public enum EvidenceKind
{
    /// <summary>A regulatory filing, for example sec:KO:10-K:FY2025.</summary>
    Filing = 1,

    /// <summary>A named metric value from a data source.</summary>
    Metric = 2,

    /// <summary>A web page. The only place a link is allowed.</summary>
    Url = 3,

    /// <summary>A dataset identified by its hash.</summary>
    Dataset = 4,

    /// <summary>Another Quorix node.</summary>
    Node = 5,
}
