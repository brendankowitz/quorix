// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Enforcement;

/// <summary>
/// The stored key that orders the enforcement ledger cannot be read as one. A retry does not help; an operator must
/// restore it. Not an item's own failure (<see cref="Features.Jobs.JobFailures"/>): no other row could be placed either.
/// </summary>
public sealed class EnforcementListKeyDamagedException(Exception inner)
    : Exception("The enforcement ledger's stored order key is damaged; restore it, never delete it.", inner);
