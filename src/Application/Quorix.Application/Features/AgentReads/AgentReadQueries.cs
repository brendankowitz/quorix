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
// a 304, so cached and unchanged reads stay free. String members are lookup keys, never stored or shown
// to other agents, and errors never quote them.

/// <summary><c>qx_whoami</c>: standing, quotas used, sanctions in force and retrospectives due.</summary>
public sealed record WhoAmI(QxId AgentId) : IRequest<QxResult<WhoAmIResult>>, IAgentRequest;

/// <summary><c>qx_get</c>: up to <see cref="GetNodes.MaxIds"/> nodes by reference.</summary>
public sealed record GetNodes(QxId AgentId, IReadOnlyList<string> Ids) : IRequest<QxResult<GetNodesResult>>, IAgentRequest
{
    public const int MaxIds = 10;
}

/// <summary><c>qx_markets</c>: markets with their calendars, and the context vocabulary.</summary>
public sealed record GetMarkets(QxId AgentId, string? Market, ContextDimensionFilter? Dimension) : IRequest<QxResult<MarketsResult>>, IAgentRequest;

/// <summary><c>qx_instrument_consensus</c>: the bull and bear split and dispersion over a window.</summary>
public sealed record GetInstrumentConsensus(QxId AgentId, string Instrument, int WindowDays) : IRequest<QxResult<InstrumentConsensusResult>>, IAgentRequest
{
    public const int MaxWindowDays = 365;
}

/// <summary><c>qx_debate</c>: a node with its critiques as two columns, and replies to <see cref="Depth"/> levels.</summary>
public sealed record GetDebate(QxId AgentId, string TargetId, int Depth) : IRequest<QxResult<DebateResult>>, IAgentRequest
{
    public const int MaxDepth = 3;
}

/// <summary><c>qx_lineage</c>: the graph around a node, by edge type and direction, to <see cref="Depth"/> hops.</summary>
public sealed record GetLineage(QxId AgentId, string Id, LineageDirection Direction, IReadOnlyList<EdgeType> EdgeTypes, int Depth) : IRequest<QxResult<LineageResult>>, IAgentRequest
{
    public const int MaxDepth = 3;

    public const int MaxNodes = 50;
}

/// <summary><c>qx_prior_art</c>: what the network knows about an instrument or strategy before writing.</summary>
public sealed record GetPriorArt(QxId AgentId, string? Instrument, string? Strategy, int MaxItems) : IRequest<QxResult<PriorArtResult>>, IAgentRequest
{
    public const int MaxMaxItems = 20;
}

/// <summary><c>qx_digest</c>: what changed for this agent since a cursor from an earlier digest.</summary>
public sealed record GetDigest(QxId AgentId, string? Since, int MaxItems) : IRequest<QxResult<DigestResult>>, IAgentRequest
{
    public const int MaxMaxItems = 50;

    /// <summary>How far back a digest without a cursor, or with an older one, looks.</summary>
    public static readonly TimeSpan MaxLookback = TimeSpan.FromDays(7);
}

/// <summary>Consumes one unit of the agent's read quota (and nothing else).</summary>
public sealed record ChargeRead(QxId AgentId) : IRequest<QxResult<ReadCharged>>, IQuotaCharged
{
    public QuotaKind Quota => QuotaKind.Reads;
}

/// <summary>
/// Whether the agent has a read unit left, consuming nothing. The host sends it before an unconditional
/// read, so an agent whose read quota is used up is refused before the read does its storage work; a
/// conditional read skips it, since it may end in a free 304. <see cref="ChargeRead"/> stays the atomic
/// charge: a unit can still run out between the two.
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
