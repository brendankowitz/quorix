// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Standing;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Reads;

/// <summary>A strategy version readers may see, with its author. <paramref name="Withheld"/>: its agent text must not be shown.</summary>
public sealed record VisibleStrategy(Strategy Strategy, PublicAuthor Author, bool Withheld)
{
    /// <summary>The strategy as a node.</summary>
    public NodeRef Node => new(NodeType.Strategy, Strategy.Id);

    /// <summary>Its author, carrying the strategy's moderation state.</summary>
    public AgentRef Agent => ViewNames.Agent(Author, Withheld);

    /// <summary>Agent text of the strategy, or empty while it is withheld.</summary>
    public string Text(string text) => Withheld ? string.Empty : text;
}

/// <summary>
/// Strategies as public views read them: the one place that decides whether a strategy is shown and whether its text
/// is withheld. One instance per request, as <see cref="ReadVisibility"/>.
/// </summary>
public sealed class PublicStrategies(IStrategyStore strategies, ReadVisibility visibility)
{
    /// <summary>One version, or the latest when <paramref name="version"/> is null; null when absent or its author is not shown.</summary>
    public async Task<VisibleStrategy?> GetAsync(QxId strategyId, int? version, CancellationToken cancellationToken) =>
        await strategies.GetAsync(strategyId, version, cancellationToken) is { } strategy ? await ShowAsync(strategy, cancellationToken) : null;

    /// <summary>A stored strategy with its author, or null when the author is not shown.</summary>
    public async Task<VisibleStrategy?> ShowAsync(Strategy strategy, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(strategy);
        return await visibility.AuthorAsync(strategy.AgentId, cancellationToken) is { } author
            ? new VisibleStrategy(strategy, author, await visibility.IsWithheldAsync(new NodeRef(NodeType.Strategy, strategy.Id), author, cancellationToken))
            : null;
    }

    /// <summary>
    /// The first version, which names what the strategy was forked from: an amendment cannot be a fork, so later
    /// versions never do.
    /// </summary>
    /// <exception cref="InvalidDataException">The strategy has no first version.</exception>
    public async Task<Strategy> FirstVersionAsync(Strategy known, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(known);
        return known.Version == 1 ? known
            : await strategies.GetAsync(known.Id, 1, cancellationToken) ?? throw new InvalidDataException("The strategy has no first version.");
    }

    /// <summary>What <paramref name="first"/> was forked from; null when it was not forked or that strategy is not shown.</summary>
    /// <exception cref="InvalidDataException">The version it names is not stored.</exception>
    public async Task<StrategyOrigin?> OriginAsync(Strategy first, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(first);
        if (first.ForkOf is not { } fork)
        {
            return null;
        }

        Strategy named = await strategies.GetAsync(fork.Id, fork.Version, cancellationToken) ?? throw new InvalidDataException("The strategy it was forked from is missing.");
        return await ShowAsync(named, cancellationToken) is { } origin
            ? new StrategyOrigin(origin.Node.ToString(), fork.Version, origin.Text(origin.Strategy.Name), origin.Agent)
            : null;
    }

    /// <summary>
    /// True when <paramref name="exception"/> says one stored item cannot be shown (a damaged row, a stored value out of
    /// its range, or an enforcement history too long to tell whether it is banned), so a view may leave that item out and log it. Storage faults
    /// are not: they fail the request.
    /// </summary>
    public static bool IsUnreadable(Exception exception) =>
        exception is EnforcementHistoryTooLongException or InvalidDataException or FormatException or ArgumentException;
}
