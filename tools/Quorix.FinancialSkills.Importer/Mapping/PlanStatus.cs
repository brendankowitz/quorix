// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.FinancialSkills.Importer.Mapping;

/// <summary>What the import does with a planned write.</summary>
public enum PlanStatus
{
    /// <summary>Sent on this run.</summary>
    Ready = 1,

    /// <summary>Already published by an earlier run (recorded in the state file); skipped.</summary>
    Published = 2,

    /// <summary>Not yet possible, for a reason a later run can see resolved (a thesis that has not expired, a retrospective not yet published).</summary>
    Deferred = 3,

    /// <summary>Cannot be imported as the journal and options stand; the errors say why.</summary>
    Invalid = 4,
}
