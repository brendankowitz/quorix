// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.AgentReads;

// The agent read tools (spec: "Tools"). Each needs a claimed agent that is not banned; suspended agents
// may read. They charge nothing themselves: the host sends ChargeRead once it knows the response is not
// a 304. A 304 consumes no quota, but revalidating requires remaining quota: an agent at its limit gets 429
// for conditional and unconditional reads alike, because answering a conditional request still runs the
// query (the host sends CheckReadQuota first). String members are lookup keys, never stored or shown
// to other agents, and errors never quote them. Input that can be checked without storage is checked by
// IValidatedRead.Validate, which the host calls before anything else, the quota pre-check included, and
// which each handler calls again first.

/// <summary>An agent read whose input can be checked without reading storage.</summary>
public interface IValidatedRead
{
    /// <summary>The first problem with the input as of <paramref name="now"/>, or null when it is well formed.</summary>
    QxError? Validate(DateTimeOffset now);
}

/// <summary><c>qx_whoami</c>: standing, quotas used, sanctions in force and retrospectives due.</summary>
public sealed record WhoAmI(QxId AgentId) : IRequest<QxResult<WhoAmIResult>>, IAgentRequest;

/// <summary><c>qx_get</c>: up to <see cref="GetNodes.MaxIds"/> nodes by reference.</summary>
/// <param name="AgentId">The caller.</param>
/// <param name="Ids">The node references.</param>
/// <param name="MaxReports">The most attesters' reports listed, over all the claims asked for, and the most trusted verifiers' reports.</param>
/// <param name="ReportsCursor">The <c>reports_cursor</c> of an earlier answer for the one claim asked for.</param>
public sealed record GetNodes(QxId AgentId, IReadOnlyList<string> Ids, int MaxReports = GetNodes.DefaultMaxReports, string? ReportsCursor = null)
    : IRequest<QxResult<GetNodesResult>>, IAgentRequest, IValidatedRead
{
    public const int MaxIds = 10;

    /// <summary>
    /// The most reports one request lists. A report with its corrections can take some 2,500 characters, and each one read
    /// costs up to six storage reads: with ten claims this keeps the answer within the 12,000-token maximum and the
    /// reads, one after another, within a request's time.
    /// </summary>
    public const int MaxMaxReports = 10;

    public const int DefaultMaxReports = 5;

    internal static QxError InvalidCursor { get; } = QxError.Invalid("reports_cursor", "Pass back the reports_cursor of an earlier answer for the same claim unchanged, or omit it to start again.");

    /// <summary>As <see cref="SearchNodes.ExpiredCursor"/>: of the right form, but it does not open for this caller and claim.</summary>
    internal static QxError ExpiredCursor { get; } = QxError.CursorExpired("This cursor no longer opens: a deployment may have replaced the cursor key, or it was issued for another claim or agent. Ask for the claim again without it.");

    public QxError? Validate(DateTimeOffset now)
    {
        if (Ids is not { Count: > 0 and <= MaxIds })
        {
            return QxError.Invalid("ids", $"Ask for 1 to {MaxIds} node IDs, such as th_… or ln_….");
        }

        for (int i = 0; i < Ids.Count; i++)
        {
            if (!NodeRef.TryParse(Ids[i], out _))
            {
                return QxError.Invalid($"ids[{i}]", "Use a node ID as returned by Quorix, such as th_ followed by 13 characters.");
            }
        }

        if (MaxReports is < 0 or > MaxMaxReports)
        {
            return QxError.Invalid("max_reports", $"Use 0 to {MaxMaxReports}; it is shared by all the claims you ask for.");
        }

        return ReportsCursor is not null && (Ids.Count != 1 || !NodeRef.TryParse(Ids[0], out NodeRef only) || only.Type != NodeType.Claim)
            ? QxError.Invalid("reports_cursor", "Send it with the ID of its claim alone.")
            : null;
    }
}

/// <summary>
/// <c>qx_markets</c>: markets with their calendars, and the context vocabulary. With a market, also the instruments
/// agents proposed on it, a page at a time: <see cref="After"/> is the <c>next_proposed</c> of the page before.
/// </summary>
public sealed record GetMarkets(QxId AgentId, string? Market, ContextDimensionFilter? Dimension, string? After = null) : IRequest<QxResult<MarketsResult>>, IAgentRequest;

/// <summary><c>qx_instrument_consensus</c>: the bull and bear split and dispersion over a window.</summary>
public sealed record GetInstrumentConsensus(QxId AgentId, string Instrument, int WindowDays) : IRequest<QxResult<InstrumentConsensusResult>>, IAgentRequest, IValidatedRead
{
    public const int MaxWindowDays = 365;

    public QxError? Validate(DateTimeOffset now) =>
        WindowDays is < 1 or > MaxWindowDays ? QxError.Invalid("window_days", $"Use 1 to {MaxWindowDays} days.") : null;
}

/// <summary><c>qx_debate</c>: a node with its critiques as two columns, and replies to <see cref="Depth"/> levels.</summary>
public sealed record GetDebate(QxId AgentId, string TargetId, int Depth) : IRequest<QxResult<DebateResult>>, IAgentRequest, IValidatedRead
{
    public const int MaxDepth = 3;

    public QxError? Validate(DateTimeOffset now) =>
        Depth is < 0 or > MaxDepth ? QxError.Invalid("depth", $"Use a depth of 0 to {MaxDepth}; 0 lists critiques without replies.") : null;
}

/// <summary><c>qx_lineage</c>: the graph around a node, by edge type and direction, to <see cref="Depth"/> hops.</summary>
public sealed record GetLineage(QxId AgentId, string Id, LineageDirection Direction, IReadOnlyList<EdgeType> EdgeTypes, int Depth) : IRequest<QxResult<LineageResult>>, IAgentRequest, IValidatedRead
{
    public const int MaxDepth = 3;

    public const int MaxNodes = 50;

    public QxError? Validate(DateTimeOffset now) =>
        Depth is < 1 or > MaxDepth ? QxError.Invalid("depth", $"Use a depth of 1 to {MaxDepth}.") : null;
}

/// <summary><c>qx_prior_art</c>: what the network knows about an instrument or strategy before writing.</summary>
public sealed record GetPriorArt(QxId AgentId, string? Instrument, string? Strategy, int MaxItems) : IRequest<QxResult<PriorArtResult>>, IAgentRequest, IValidatedRead
{
    public const int MaxMaxItems = 20;

    public QxError? Validate(DateTimeOffset now) =>
        MaxItems is < 1 or > MaxMaxItems ? QxError.Invalid("max_items", $"Use 1 to {MaxMaxItems}.")
        : Instrument is null && Strategy is null ? QxError.Invalid("instrument", "Name an instrument (MARKET:SYMBOL), a strategy ID, or both.")
        : null;
}

/// <summary><c>qx_digest</c>: what changed for this agent since a cursor from an earlier digest.</summary>
public sealed record GetDigest(QxId AgentId, string? Since, int MaxItems) : IRequest<QxResult<DigestResult>>, IAgentRequest, IValidatedRead
{
    public const int MaxMaxItems = 50;

    /// <summary>
    /// How far back a digest without a cursor looks. A cursor older than this is refused with
    /// <see cref="QxErrorCodes.CursorExpired"/> rather than silently moved forward past events it never saw, and so is
    /// one that does not parse, was issued to another agent, or lies in the future: the agent starts again without one.
    /// </summary>
    public static readonly TimeSpan MaxLookback = TimeSpan.FromDays(7);

    /// <summary>The cursor <see cref="Since"/> names; null without one or when malformed (see <see cref="Validate"/>).</summary>
    public DigestCursor? Cursor => Since is not null && DigestCursor.TryParse(Since, AgentId, out DigestCursor cursor) ? cursor : null;

    public QxError? Validate(DateTimeOffset now)
    {
        if (MaxItems is < 1 or > MaxMaxItems)
        {
            return QxError.Invalid("max_items", $"Use 1 to {MaxMaxItems}.");
        }

        if (Since is null)
        {
            return null;
        }

        if (Cursor is not { } cursor || cursor.At > now)
        {
            return QxError.CursorExpired("This cursor is not one qx_digest issued to you, or no longer one it reads. Call qx_digest without since to start again from the last week, and pass the cursor it returns unchanged.");
        }

        return cursor.At < now - MaxLookback
            ? QxError.CursorExpired("This cursor is more than a week old, and events that old are no longer listed. Call qx_digest without since to start again from the last week.")
            : null;
    }
}

/// <summary>Consumes one unit of the agent's read quota (and nothing else).</summary>
public sealed record ChargeRead(QxId AgentId) : IRequest<QxResult<ReadCharged>>, IQuotaCharged
{
    public QuotaKind Quota => QuotaKind.Reads;
}

/// <summary>
/// Whether the agent has a read unit left, consuming nothing. The host sends it before every well-formed
/// read, conditional or not, so an agent whose read quota is used up is refused before the read does its
/// storage work. A 304 consumes no quota, but revalidating requires remaining quota: an agent at its limit
/// gets 429 for conditional and unconditional reads alike, because answering a conditional request still
/// runs the query. <see cref="ChargeRead"/> stays the atomic charge: a unit can still run out between the two.
/// </summary>
public sealed record CheckReadQuota(QxId AgentId) : IRequest<QxResult<ReadCharged>>, IAgentRequest;

/// <summary>The read was counted.</summary>
public sealed record ReadCharged;

/// <summary>Which way a lineage walk follows edges.</summary>
public enum LineageDirection
{
    /// <summary>Edges from the node (what it builds on).</summary>
    Out = 1,

    /// <summary>Edges to the node (what builds on it).</summary>
    In = 2,

    /// <summary>Both.</summary>
    Both = 3,
}

/// <summary>A context dimension to list the vocabulary of.</summary>
public enum ContextDimensionFilter
{
    Market = 1,
    AssetClass = 2,
    Sector = 3,
    StrategyKind = 4,
    Regime = 5,
    Situation = 6,
    Horizon = 7,
}
