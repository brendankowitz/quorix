// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.FinancialSkills.Importer.Mapping;

/// <summary>The Quorix object a planned write creates, in the order writes are sent.</summary>
public enum WriteKind
{
    Strategy = 1,
    Thesis = 2,
    Retrospective = 3,
    Learning = 4,

    /// <summary>A journal file that could not be read; it never becomes a write.</summary>
    File = 5,
}
