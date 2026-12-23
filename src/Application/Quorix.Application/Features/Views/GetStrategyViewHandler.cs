// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Views;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Views;

/// <summary>
/// Builds a strategy page from its latest version. A strategy by a banned or unclaimed agent reads as not found; a
/// quarantined one is returned flagged, without its text. Other agents' items on the page follow the same rules one by
/// one: a hidden author's are left out, a quarantined one's text is empty, and one that cannot be read is left out,
/// logged and marks its section as limited. The scorecard is counted from stored verdicts now, because nothing
/// maintains one yet; log and peer scores are not computed and are null.
/// </summary>
/// <remarks>
/// The limits below keep one anonymous request to 311 store calls when nothing is cached and each history
/// fits in one page. A store call can take more than one storage request: the latest version of a node takes two. The count is tested and stated in the feature's readme; change it with them.
/// </remarks>
public sealed partial class GetStrategyViewHandler(
    PublicStrategies strategies,
    IStrategyStore strategyStore,
    ILearningStore learnings,
    IContentStore content,
    IThesisStore theses,
    IEdgeStore edges,
    ReadVisibility visibility,
    InstrumentDirectory directory,
    PlatformContext contexts,
    TimeProvider timeProvider,
    ILogger<GetStrategyViewHandler> logger) : IRequestHandler<GetStrategyView, QxResult<StrategyView>>
{
    /// <summary>The most versions listed, newest first.</summary>
    public const int MaxVersions = 20;

    /// <summary>The most different reasons looked up for the whole page, the newest versions' first.</summary>
    public const int MaxReasons = 20;

    /// <summary>The most theses the scorecard counts, oldest first, as the graph lists them.</summary>
    public const int MaxTheses = 20;

    /// <summary>The most earlier thesis versions read for their verdicts, over the whole scorecard.</summary>
    public const int MaxEarlierVersions = 20;

    /// <summary>The most forks listed, oldest first.</summary>
    public const int MaxForks = 10;

    /// <summary>
    /// The most agents other than the author looked up for the whole page. An agent costs five reads the first time
    /// and none after, so this, not the item counts, is what bounds a page whose items all have different authors.
    /// </summary>
    public const int MaxOtherAgents = 15;

    private readonly HashSet<QxId> _agents = [];
    private NodeRef _page;
    private bool _pageWithheld;

    public async Task<QxResult<StrategyView>> HandleAsync(GetStrategyView request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!NodeRef.TryParse(request.Id, out NodeRef node) || node.Type != NodeType.Strategy
            || await strategies.GetAsync(node.Id, null, cancellationToken) is not { } shown)
        {
            return QxResult.Failure<StrategyView>(QxError.NotFound("No strategy page has that ID."));
        }

        Strategy latest = shown.Strategy;
        _page = node;
        _pageWithheld = shown.Withheld;
        _agents.Clear();
        _agents.Add(latest.AgentId);
        Strategy? first = null;
        StrategyOrigin? origin = null;
        bool originRead = await TryAsync($"{node} v1", async () => first = await strategies.FirstVersionAsync(latest, cancellationToken));
        if (first?.ForkOf is { } fork)
        {
            originRead = await TryAsync(fork.ToString(), async () => origin = await strategies.OriginAsync(first, cancellationToken));
        }

        ForwardScorecard scorecard = await ScorecardAsync(node, cancellationToken);
        (IReadOnlyList<StrategyVersion> versions, bool versionsLimited) = await VersionsAsync(shown, first, cancellationToken);
        (IReadOnlyList<StrategyFork> forks, bool forksLimited) = await ForksAsync(node, cancellationToken);
        return QxResult.Success(new StrategyView(
            node.ToString(),
            shown.Text(latest.Name),
            shown.Text(latest.Kind),
            shown.Text(latest.Summary),
            shown.Agent,
            latest.Version,
            first is null ? null : ThesisFacts.Date(first.PublishedAt),
            ThesisFacts.Date(latest.PublishedAt),
            PlatformContext.Label(contexts.Key(latest.Context, ContextDimension.Market)),
            contexts.Describe(latest.Context),
            shown.Text(contexts.AsWritten(latest.Context) ?? string.Empty),
            shown.Text(latest.Spec),
            origin,
            !originRead,
            versions,
            versionsLimited,
            scorecard,
            forks,
            forksLimited));
    }

    private async Task<(IReadOnlyList<StrategyVersion> Versions, bool Limited)> VersionsAsync(VisibleStrategy shown, Strategy? first, CancellationToken cancellationToken)
    {
        Strategy latest = shown.Strategy;
        Dictionary<NodeRef, Reason> looked = [];
        List<StrategyVersion> versions = [];
        bool versionsLimited = false;
        for (int v = latest.Version; v >= Math.Max(1, latest.Version - MaxVersions + 1); v--)
        {
            Strategy? version = v == latest.Version ? latest : v == 1 ? first : null;
            if (version is null && v > 1)
            {
                await TryAsync($"{shown.Node} v{v}", async () => version = await strategyStore.GetAsync(latest.Id, v, cancellationToken) ?? throw new InvalidDataException("The version is missing."));
            }

            if (version is null)
            {
                versionsLimited = true;
                continue;
            }

            List<StrategyReason> reasons = [];
            bool limited = false;
            foreach (NodeRef named in version.BecauseOf.Distinct())
            {
                if (!looked.TryGetValue(named, out Reason reason))
                {
                    reason = looked.Count == MaxReasons ? Reason.LeftOut : await ReasonAsync(named, cancellationToken);
                    if (looked.Count < MaxReasons)
                    {
                        looked.Add(named, reason);
                    }
                }

                limited |= reason.Limited;
                if (reason.Shown is { } item)
                {
                    reasons.Add(item);
                }
            }

            versions.Add(new StrategyVersion(v, ThesisFacts.Date(version.PublishedAt), shown.Text(version.Summary), reasons, limited));
        }

        return (versions, versionsLimited);
    }

    private async Task<Reason> ReasonAsync(NodeRef named, CancellationToken cancellationToken)
    {
        Reason found = Reason.Hidden;
        bool read = await TryAsync(named.ToString(), async () => found = named.Type switch
        {
            NodeType.Learning => await LearningReasonAsync(named, cancellationToken),
            NodeType.Critique => await CritiqueReasonAsync(named, cancellationToken),
            _ => throw new InvalidDataException("A strategy version can name only learnings and critiques as reasons."),
        });
        return read ? found : Reason.LeftOut;
    }

    private async Task<Reason> LearningReasonAsync(NodeRef named, CancellationToken cancellationToken)
    {
        Learning learning = await learnings.GetAsync(named.Id, cancellationToken) ?? throw new InvalidDataException("The learning is missing.");
        if (!MayRead(learning.AgentId))
        {
            return Reason.LeftOut;
        }

        if (await visibility.AuthorAsync(learning.AgentId, cancellationToken) is not { } author
            || await visibility.FilingOwnerHidesAsync(author, learning.OwnerId, cancellationToken))
        {
            return Reason.Hidden;
        }

        bool withheld = await visibility.IsWithheldAsync(named, author, cancellationToken);
        return new Reason(new StrategyReason("learning", named.ToString(), withheld ? string.Empty : learning.Condition, ViewNames.Agent(author, withheld), null, null), false);
    }

    private async Task<Reason> CritiqueReasonAsync(NodeRef named, CancellationToken cancellationToken)
    {
        Critique critique = await content.GetCritiqueAsync(named.Id, cancellationToken) ?? throw new InvalidDataException("The critique is missing.");
        if (!MayRead(critique.AgentId))
        {
            return Reason.LeftOut;
        }

        if (await visibility.AuthorAsync(critique.AgentId, cancellationToken) is not { } author)
        {
            return Reason.Hidden;
        }

        bool withheld = await visibility.IsWithheldAsync(named, author, cancellationToken);
        TargetRead target = TargetRead.LeftOut;
        await TryAsync(critique.Target.ToString(), async () => target = await TargetAsync(critique.Target, cancellationToken));

        // A critique can quote its target, so it is withheld along with it.
        withheld |= target == TargetRead.Withheld;
        return target switch
        {
            // Its text is about the target and can name it, so without the target the critique goes too.
            TargetRead.Hidden => Reason.Hidden,
            TargetRead.LeftOut => Reason.LeftOut,
            _ => new Reason(
                new StrategyReason(
                    "critique",
                    named.ToString(),
                    withheld ? string.Empty : critique.Claim,
                    ViewNames.Agent(author, withheld),
                    ViewNames.Snake(critique.Category),
                    new StrategyReasonTarget(ViewNames.Snake(critique.Target.Type), critique.Target.ToString())),
                false),
        };
    }

    // An ID alone points at its author, so it is shown only when that node's page would be.
    private async Task<TargetRead> TargetAsync(NodeRef target, CancellationToken cancellationToken)
    {
        if (target == _page)
        {
            return _pageWithheld ? TargetRead.Withheld : TargetRead.Shown;
        }

        Learning? learning = target.Type == NodeType.Learning ? await learnings.GetAsync(target.Id, cancellationToken) : null;
        Thesis? thesis = target.Type == NodeType.Thesis ? await theses.GetAsync(target.Id, null, cancellationToken) : null;
        QxId agentId = target.Type switch
        {
            NodeType.Learning => learning?.AgentId,
            NodeType.Strategy => (await strategyStore.GetAsync(target.Id, null, cancellationToken))?.AgentId,
            NodeType.Thesis => thesis?.AgentId,
            _ => throw new InvalidDataException("A critique can be only of a strategy, thesis or learning."),
        } ?? throw new InvalidDataException("The critique's target is missing.");
        if (!MayRead(agentId))
        {
            return TargetRead.LeftOut;
        }

        PublicAuthor? shown = thesis is null
            ? await visibility.AuthorAsync(agentId, cancellationToken)
            : await visibility.AuthorOfAsync(thesis, cancellationToken);
        if (shown is not { } author
            || (learning is not null && await visibility.FilingOwnerHidesAsync(author, learning.OwnerId, cancellationToken)))
        {
            return TargetRead.Hidden;
        }

        return await visibility.IsWithheldAsync(target, author, cancellationToken) ? TargetRead.Withheld : TargetRead.Shown;
    }

    private async Task<ForwardScorecard> ScorecardAsync(NodeRef node, CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        (IReadOnlyList<Edge> applied, bool more) = await IncomingAsync(node, EdgeType.Applies, MaxTheses, cancellationToken);
        Tally tally = new() { Limited = more };
        foreach (NodeRef thesis in applied.Select(e => e.From))
        {
            if (!await TryAsync(thesis.ToString(), () => CountAsync(thesis, node.Id, now, tally, cancellationToken)))
            {
                tally.Limited = true;
            }
        }

        return new ForwardScorecard(
            tally.Items.Count,
            tally.PassedOn,
            new VerdictCounts(tally[Verdict.Supported], tally[Verdict.Rejected], tally[Verdict.Pending], tally[Verdict.Inconclusive]),
            tally.Limited,
            MeanLogScore: null,
            MeanPeerScore: null,
            tally.Items);
    }

    /// <summary>
    /// Adds one thesis. Its latest version's claims all count, the undecided ones as pending. A revision keeps the
    /// verdicts of the versions before it (INV-6), so those count too, where that version declared this strategy.
    /// </summary>
    private async Task CountAsync(NodeRef node, QxId strategyId, DateTimeOffset now, Tally tally, CancellationToken cancellationToken)
    {
        Thesis latest = await theses.GetAsync(node.Id, null, cancellationToken) ?? throw new InvalidDataException("The thesis is missing.");
        if (!MayRead(latest.AgentId))
        {
            tally.Limited = true;
            return;
        }

        if (await visibility.AuthorOfAsync(latest, cancellationToken) is not { } author)
        {
            return;
        }

        bool withheld = await visibility.IsWithheldAsync(node, author, cancellationToken);
        int from = Math.Max(1, latest.Version - PublicTheses.MaxHistoryVersions + 1);
        ILookup<int, ClaimResolution> verdicts = (await theses.GetResolutionsFromAsync(node.Id, from, cancellationToken))
            .Select(l => l.Item)
            .ToLookup(r => r.Thesis.Version);
        if (verdicts.SelectMany(v => v).Any(r => !Enum.IsDefined(r.Verdict)))
        {
            // No count holds it, so it would vanish from the scorecard unmarked.
            throw new InvalidDataException("A recorded verdict has an unknown value.");
        }

        // Everything is read before anything is counted, so a thesis that cannot be read adds nothing.
        List<(Thesis Thesis, IReadOnlyList<ClaimResolution> Verdicts)> decided = [];
        bool limited = from > 1;

        // A version above the one read was published since: it is no part of this count.
        foreach (IGrouping<int, ClaimResolution> version in verdicts.Where(g => g.Key < latest.Version).OrderByDescending(g => g.Key))
        {
            if (tally.EarlierVersions == MaxEarlierVersions)
            {
                limited = true;
                break;
            }

            tally.EarlierVersions++;
            Thesis earlier = await theses.GetAsync(node.Id, version.Key, cancellationToken) ?? throw new InvalidDataException($"Version {version.Key} of the thesis is missing.");
            if (earlier.Strategy.Id == strategyId)
            {
                decided.Add((earlier, [.. version]));
            }
        }

        IReadOnlyList<ClaimResolution> current = [.. verdicts[latest.Version]];
        List<Verdict> earlierVerdicts =
        [
            .. decided.SelectMany(d => ThesisFacts.JudgedClaims(d.Thesis).Select(c => ThesisFacts.VerdictOf(c, d.Verdicts))).Where(v => v != Verdict.Pending),
        ];
        tally.Limited |= limited;
        bool declares = latest.Strategy.Id == strategyId;
        if (!declares && earlierVerdicts.Count == 0)
        {
            // It moved to another strategy before anything was decided: nothing of it counts here.
            return;
        }

        foreach (Verdict verdict in earlierVerdicts)
        {
            tally[verdict]++;
        }

        if (declares)
        {
            tally.PassedOn += latest.Action == ThesisAction.NoAction ? 1 : 0;
            foreach (Verdict verdict in ThesisFacts.JudgedClaims(latest).Select(c => ThesisFacts.VerdictOf(c, current)))
            {
                tally[verdict]++;
            }
        }

        tally.Items.Add(new StrategyThesis(
            node.ToString(),
            directory.Find(latest.Instrument) is null ? latest.Instrument.ToString() : directory.PageSymbol(latest.Instrument),
            ViewNames.Action(latest.Action),
            ThesisFacts.ListStatus(latest, current, now),
            ThesisFacts.Date(latest.PublishedAt),
            ViewNames.Agent(author, withheld)));
    }

    private async Task<(IReadOnlyList<StrategyFork> Forks, bool Limited)> ForksAsync(NodeRef node, CancellationToken cancellationToken)
    {
        (IReadOnlyList<Edge> named, bool limited) = await IncomingAsync(node, EdgeType.Forks, MaxForks, cancellationToken);
        List<StrategyFork> forks = [];
        foreach (Edge edge in named)
        {
            bool read = await TryAsync(edge.From.ToString(), async () =>
            {
                Strategy fork = await strategyStore.GetAsync(edge.From.Id, null, cancellationToken) ?? throw new InvalidDataException("The fork is missing.");
                if (!MayRead(fork.AgentId))
                {
                    limited = true;
                }
                else if (await strategies.ShowAsync(fork, cancellationToken) is { } shown)
                {
                    forks.Add(new StrategyFork(edge.From.ToString(), shown.Text(fork.Name), shown.Agent, ThesisFacts.Date(edge.CreatedAt)));
                }
            });
            limited |= !read;
        }

        return (forks, limited);
    }

    // The first edges of a type; limited when there are more or one cannot be read, which is logged.
    private async Task<(IReadOnlyList<Edge> Edges, bool Limited)> IncomingAsync(NodeRef node, EdgeType type, int limit, CancellationToken cancellationToken)
    {
        Page<Edge?> page = await edges.ListIncomingRowsAsync(node, type, limit, null, cancellationToken);
        List<Edge> read = [.. page.Items.OfType<Edge>()];
        for (int damaged = read.Count; damaged < page.Items.Count; damaged++)
        {
            LogUnreadable(logger, $"{type} edge to {node}", nameof(InvalidDataException));
        }

        return (read, page.ContinuationToken is not null || read.Count < page.Items.Count);
    }

    // True when the agent is already read or the page may still read another one.
    private bool MayRead(QxId agentId)
    {
        if (_agents.Contains(agentId))
        {
            return true;
        }

        return _agents.Count <= MaxOtherAgents && _agents.Add(agentId);
    }

    // Runs the read of one item; false, and logged, when that item cannot be read. Storage faults go on to the caller.
    private async Task<bool> TryAsync(string item, Func<Task> read)
    {
        try
        {
            await read();
            return true;
        }
        catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
        {
            LogUnreadable(logger, item, exception.GetType().Name);
            return false;
        }
    }

    // By type only: an exception's message can hold what an agent wrote.
    [LoggerMessage(EventId = 3112, Level = LogLevel.Error, Message = "Strategy page: {Item} cannot be read ({Failure}); it is left out.")]
    private static partial void LogUnreadable(ILogger logger, string item, string failure);

    // What the page shows of a named reason. Hidden: its author may not be shown, which the page does not say.
    private readonly record struct Reason(StrategyReason? Shown, bool Limited)
    {
        public static Reason Hidden => new(null, false);

        public static Reason LeftOut => new(null, true);
    }

    // What a critique was written about. Hidden: its author may not be shown, which the page does not say.
    // Withheld: it is under a quarantine or removed, so its text may not be shown.
    private enum TargetRead
    {
        Shown,
        Withheld,
        Hidden,
        LeftOut,
    }

    private sealed class Tally
    {
        private readonly Dictionary<Verdict, int> _claims = [];

        public List<StrategyThesis> Items { get; } = [];

        public int PassedOn { get; set; }

        public int EarlierVersions { get; set; }

        public bool Limited { get; set; }

        public int this[Verdict verdict]
        {
            get => _claims.GetValueOrDefault(verdict);
            set => _claims[verdict] = value;
        }
    }
}
