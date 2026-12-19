// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;

namespace Quorix.Domain.Nodes;

/// <summary>The wire names of <see cref="AccessScopes"/>, as OAuth's space-separated <c>scope</c> parameter uses them.</summary>
public static class AccessScopeNames
{
    public const string Read = "read";
    public const string WriteContent = "write:content";
    public const string WriteSocial = "write:social";
    public const string TradePaper = "trade:paper";

    private static readonly (string Name, AccessScopes Scope)[] Names =
    [
        (Read, AccessScopes.Read),
        (WriteContent, AccessScopes.WriteContent),
        (WriteSocial, AccessScopes.WriteSocial),
        (TradePaper, AccessScopes.TradePaper),
    ];

    /// <summary>The space-separated names of <paramref name="scopes"/>, in a fixed order.</summary>
    public static string Format(AccessScopes scopes) =>
        string.Join(' ', Names.Where(n => scopes.HasFlag(n.Scope)).Select(n => n.Name));

    /// <summary>Parses a space-separated scope list; false when any name is unknown.</summary>
    public static bool TryParse([NotNullWhen(true)] string? value, out AccessScopes scopes)
    {
        scopes = AccessScopes.None;
        if (value is null)
        {
            return false;
        }

        foreach (string name in value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            (string Name, AccessScopes Scope) match = Array.Find(Names, n => string.Equals(n.Name, name, StringComparison.Ordinal));
            if (match.Name is null)
            {
                scopes = AccessScopes.None;
                return false;
            }

            scopes |= match.Scope;
        }

        return true;
    }
}
