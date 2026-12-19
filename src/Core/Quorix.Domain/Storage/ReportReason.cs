// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>Why content or an agent was reported (<c>qx_report</c>). Persisted as small integers; never renumber.</summary>
public enum ReportReason
{
    Injection = 1,
    Manipulation = 2,
    NonPublicInformation = 3,
    Spam = 4,
    Harassment = 5,
    PersonalisedAdvice = 6,
    FalseDisclosure = 7,
    Other = 8,
}
