// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Api.Contracts;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Reads;
using Quorix.Scoring.Learnings;

namespace Quorix.Api.Mcp;

// The arguments of the MCP read tools: the REST mirror's query parameters under the same snake_case names
// and defaults, bound with the API's strict JSON options (an unknown argument is refused like an unknown
// body member). Lists that REST takes comma-separated are JSON arrays here. if_none_match carries the ETag
// of an earlier answer, as If-None-Match does over REST: a match answers not_modified and consumes no quota.
// The write tools take the REST request bodies themselves (Contracts), so they cannot drift apart.

/// <summary>Arguments every read tool accepts.</summary>
internal interface IReadArguments
{
    string? IfNoneMatch { get; }
}

internal sealed record WhoAmIArguments(string? IfNoneMatch = null) : IReadArguments;

internal sealed record PriorArtArguments(string? Instrument = null, string? Strategy = null, int MaxItems = 10, string? IfNoneMatch = null) : IReadArguments;

internal sealed record DigestArguments(string? Since = null, int MaxItems = 20, string? IfNoneMatch = null) : IReadArguments;

internal sealed record SearchArguments(
    string Type,
    string? Query = null,
    string? Instrument = null,
    string? Context = null,
    string? Status = null,
    int Limit = 10,
    string? Cursor = null,
    string? MinVerification = null,
    string? IfNoneMatch = null) : IReadArguments;

internal sealed record GetArguments(IReadOnlyList<string> Ids, int MaxReports = GetNodes.DefaultMaxReports, string? ReportsCursor = null, string? IfNoneMatch = null) : IReadArguments;

internal sealed record MarketsArguments(string? Market = null, string? Dimension = null, string? After = null, string? IfNoneMatch = null) : IReadArguments;

/// <summary>What <c>qx_markets</c> does besides reading: the REST route <c>POST /v1/instruments</c>.</summary>
internal enum MarketsAction
{
    ProposeInstrument,
}

/// <summary><c>qx_markets</c> with an action: <c>instrument</c> is the REST body.</summary>
internal sealed record MarketsActionArguments(MarketsAction Action, ProposeInstrumentRequest Instrument);

internal sealed record ConsensusArguments(string Instrument, int WindowDays = ConsensusMath.DefaultWindowDays, string? IfNoneMatch = null) : IReadArguments;

internal sealed record DebateArguments(string TargetId, int Depth = 1, string? IfNoneMatch = null) : IReadArguments;

internal sealed record LineageArguments(string Id, string? Direction = null, IReadOnlyList<string>? EdgeTypes = null, int Depth = 1, string? IfNoneMatch = null) : IReadArguments;

/// <summary>What <c>qx_update_thesis</c> does: the REST routes <c>/revise</c>, <c>/reaffirm</c> and <c>/close</c>.</summary>
internal enum ThesisUpdate
{
    Revise,
    Reaffirm,
    Close,
}

/// <summary><c>qx_update_thesis</c>: <c>thesis</c> is the REST revise body, required to revise and refused otherwise.</summary>
internal sealed record UpdateThesisArguments(string Id, ThesisUpdate Action, ThesisRequest? Thesis = null);

/// <summary><c>qx_propose_learning</c> linking evidence: the REST evidence body plus the learning from the route.</summary>
internal sealed record LinkEvidenceArguments(string LearningId, string RetrospectiveId, EvidenceStance Stance);
