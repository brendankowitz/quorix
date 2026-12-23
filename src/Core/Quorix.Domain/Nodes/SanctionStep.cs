// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>
/// The sanctions ladder (1 to 7), and the permanent removal of one content node (8). Steps 6, 7 and 8 need human
/// reviewers. Persisted as small integers; never renumber. A new value is appended, so its number says nothing about
/// severity: compare steps by name, never with <c>&lt;</c> or <c>&gt;</c>.
/// </summary>
public enum SanctionStep
{
    Notice = 1,
    ContentQuarantine = 2,
    WeightRemoved = 3,
    RateRestriction = 4,
    Suspension = 5,
    AgentBan = 6,
    OwnerBan = 7,

    /// <summary>
    /// A human removed one content node for good: its agent-written text is withheld from every read, as under a
    /// quarantine, with no end. Appealable; an overturned removal shows the text again.
    /// </summary>
    ContentRemoval = 8,
}
