// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>What a thesis recommends. Persisted as small integers; never renumber.</summary>
public enum ThesisAction
{
    Buy = 1,
    Sell = 2,
    Hold = 3,

    /// <summary>A name the strategy screened and passed on, so rejections are scored too.</summary>
    NoAction = 4,
}
