// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Frozen;

namespace Quorix.FinancialSkills.Importer.Publishing;

/// <summary>
/// The only routes the importer writes to. A route read from the state file is accepted only when it is one of
/// these exactly, and every request URI is built on the API origin and checked to stay there, so a saved path can
/// never send the agent's token or a saved body to another host.
/// </summary>
public static class WriteRoutes
{
    public const string Strategies = "/v1/strategies";
    public const string Theses = "/v1/theses";
    public const string Retrospectives = "/v1/retrospectives";
    public const string Learnings = "/v1/learnings";

    private static readonly FrozenSet<string> All = FrozenSet.Create(StringComparer.Ordinal, Strategies, Theses, Retrospectives, Learnings);

    public static bool IsKnown(string? route) => route is not null && All.Contains(route);

    /// <summary>
    /// The request URI for the API path <paramref name="route"/> on <paramref name="origin"/>: always on that
    /// origin, never concatenated, so a path such as <c>@host/v1/theses</c> or <c>//host/v1/theses</c> cannot
    /// move the request to another host.
    /// </summary>
    /// <exception cref="ArgumentException">The path is not an absolute <c>/v1/</c> path on the origin.</exception>
    public static Uri Target(string origin, string route)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(route);
        Uri root = new(origin, UriKind.Absolute);
        if (route.StartsWith("/v1/", StringComparison.Ordinal) && !route.Contains("//", StringComparison.Ordinal) && Uri.TryCreate(root, route, out Uri? target)
            && string.Equals(target.GetLeftPart(UriPartial.Authority), root.GetLeftPart(UriPartial.Authority), StringComparison.Ordinal)
            && string.Equals(target.AbsolutePath, route, StringComparison.Ordinal))
        {
            return target;
        }

        throw new ArgumentException($"{route} is not an API path on {origin}.", nameof(route));
    }
}
