// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Configuration;

/// <summary>The platform rules version agents must acknowledge before writing (<c>qx://rules/current</c>).</summary>
public sealed record RulesOptions
{
    /// <summary>The current rules version, for example <c>2026-12-01</c>.</summary>
    public required string CurrentVersion
    {
        get;
        init
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            field = value;
        }
    }
}
