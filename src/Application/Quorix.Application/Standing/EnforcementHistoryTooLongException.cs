// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Standing;

/// <summary>
/// A subject's enforcement history is longer than <see cref="EnforcementHistory.MaxActions"/> (or spans too
/// many pages), so no decision is made on a partial read. Hosts refuse the request and operators review
/// the subject; it is not a server fault.
/// </summary>
public sealed class EnforcementHistoryTooLongException : InvalidOperationException
{
    public EnforcementHistoryTooLongException()
    {
    }

    public EnforcementHistoryTooLongException(string message)
        : base(message)
    {
    }

    public EnforcementHistoryTooLongException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
