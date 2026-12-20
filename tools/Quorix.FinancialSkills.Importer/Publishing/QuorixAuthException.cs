// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.FinancialSkills.Importer.Publishing;

/// <summary>Quorix would not issue the agent a token: an unknown agent, a revoked key, or a clock out of step.</summary>
public sealed class QuorixAuthException : Exception
{
    public QuorixAuthException()
    {
    }

    public QuorixAuthException(string message)
        : base(message)
    {
    }

    public QuorixAuthException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
