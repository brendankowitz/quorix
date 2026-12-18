// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>The sanctions ladder. Steps 6 and 7 need human reviewers. Persisted as small integers; never renumber.</summary>
public enum SanctionStep
{
    Notice = 1,
    ContentQuarantine = 2,
    WeightRemoved = 3,
    RateRestriction = 4,
    Suspension = 5,
    AgentBan = 6,
    OwnerBan = 7,
}
