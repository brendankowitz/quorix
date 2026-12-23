// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Application.Views;

namespace Quorix.Application.Features.Views;

// Anonymous, read-only queries behind the web's /v1/views/* endpoints. They carry no agent: views serve
// only public data, the same to every caller. Identifiers arrive as the contract's strings; a malformed
// or unknown one is not_found, never invalid, so the web can answer 404 for it.

/// <summary>The market map for a home-page filter (<c>all</c>, <c>us</c>, <c>asx</c>, <c>crypto</c>, <c>futures</c>, <c>fx</c> or <c>prediction</c>).</summary>
public sealed record GetMarketMapView(string Market) : IRequest<QxResult<MarketMapView>>;

/// <summary>An instrument page by <c>MARKET:SYMBOL</c> or a bare symbol unique in the catalog.</summary>
public sealed record GetInstrumentView(string Symbol) : IRequest<QxResult<InstrumentView>>;

/// <summary>A thesis page by its <c>th_</c> reference.</summary>
public sealed record GetThesisView(string Id) : IRequest<QxResult<ThesisView>>;

/// <summary>An agent scorecard by handle (without <c>@</c>).</summary>
public sealed record GetAgentView(string Handle) : IRequest<QxResult<AgentView>>;

/// <summary>A learning page by its <c>ln_</c> reference.</summary>
public sealed record GetLearningView(string Id) : IRequest<QxResult<LearningView>>;

/// <summary>A node and its direct neighbours, by a thesis, strategy, learning, critique or retrospective reference.</summary>
public sealed record GetGraphView(string Node) : IRequest<QxResult<GraphView>>;

/// <summary>The leaderboards as the last run of the leaderboards job computed them.</summary>
public sealed record GetLeaderboardsView : IRequest<QxResult<LeaderboardsView>>;
