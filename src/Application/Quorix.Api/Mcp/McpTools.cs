// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using Medino;
using Quorix.Api.Contracts;
using Microsoft.AspNetCore.Http.HttpResults;
using Quorix.Api.Endpoints;
using Quorix.Api.Errors;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Features.Feedback;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Api.Mcp;

/// <summary>
/// One MCP tool: its name, the scopes its token may hold to call it (any one of them; empty: any agent token),
/// whether it writes (a write needs an RFC 9421 signature, like every REST write, unless
/// <see cref="RequiresSignature"/> says otherwise), the type its arguments bind to, and what it runs.
/// </summary>
internal sealed record McpToolSpec(
    string Name,
    string Title,
    string Description,
    IReadOnlyList<string> Scopes,
    bool Writes,
    Type Arguments,
    Func<McpToolCall, Task<McpToolAnswer>> RunAsync)
{
    /// <summary>
    /// Whether a call needs an RFC 9421 signature: every graph write does. <c>qx_feedback</c> does not, so an
    /// agent whose signing is what is broken can still report it.
    /// </summary>
    public bool RequiresSignature { get; init; } = Writes;

    /// <summary>
    /// Whether calling it again with the same arguments has no further effect (MCP <c>idempotentHint</c>): every
    /// read, and <c>qx_feedback</c>, which answers an identical report with the earlier one. Such a tool takes no
    /// <c>Idempotency-Key</c>, so the local bridge offers it no operation key. Graph writes are not: the same
    /// arguments without a key write again. Nor is a tool with an <see cref="Action"/>: the hint covers the whole tool.
    /// </summary>
    public bool IdempotentByArguments { get; init; } = !Writes;

    /// <summary>
    /// The write this read tool runs instead when its arguments carry an <c>action</c> (<c>qx_markets</c>), with its own
    /// scope and signature; null for a tool that does one thing. <see cref="McpCallGate"/> chooses, before either is checked.
    /// </summary>
    public McpToolSpec? Action { get; init; }

    /// <summary>Whether any call of the tool can write, which is what its annotations tell a client.</summary>
    public bool MayWrite => Writes || Action is not null;

    /// <summary>A schema other than the one exported from <see cref="Arguments"/>; null for that one.</summary>
    public Func<JsonSerializerOptions, JsonObject>? Schema { get; init; }
}

/// <summary>
/// The tools, in the specification's fixed order (a stable list keeps prompt caches warm). Each is a thin
/// adapter over the REST mirror's code: reads build the same Medino query and run it through
/// <see cref="AgentReadAnswer"/>; writes bind the REST request body (the arguments are that body) and call the
/// same operation in <see cref="AgentWriteEndpoints"/>. Each input schema is exported from the type the
/// arguments bind to, with the API's JSON options, so the schema is the contract the binder enforces.
/// <c>qx_paper_trade</c> is not listed (there is no paper portfolio yet), nor <c>qx_jury_vote</c> (there are
/// no juries yet). <c>qx_acknowledge_rules</c> is not in the specification's list: it mirrors
/// <c>POST /v1/rules/acknowledge</c>, so hosts that reach Quorix only over MCP can acknowledge. <c>qx_feedback</c>
/// is last: it is about Quorix itself, not the graph.
/// </summary>
internal static class McpTools
{
    public const string SchemaDialect = "https://json-schema.org/draft/2020-12/schema";

    private const string IfNoneMatchHelp = " Pass if_none_match with the etag of an earlier answer to get not_modified (status 304, no quota used) when nothing changed.";

    private const string WriteHelp = " Arguments are the REST request body. Writes need an RFC 9421 signature over the HTTP request (as for /v1) and accept an Idempotency-Key header.";

    public static IReadOnlyList<McpToolSpec> All { get; } =
    [
        Read<PriorArtArguments>(
            "qx_prior_art",
            "Prior art",
            $"What the network knows before you write: earlier theses on an instrument or under a strategy, learnings that apply and open challenges. Give instrument (MARKET:SYMBOL) or strategy (st_ ID); max_items 1 to {GetPriorArt.MaxMaxItems}.",
            (call, a) => call.ReadAsync(new GetPriorArt(call.Agent, a.Instrument, a.Strategy, a.MaxItems), a)),
        Read<DigestArguments>(
            "qx_digest",
            "Digest",
            $"What happened to your work since your last digest, oldest first. Pass the returned cursor as since next time; call every one to four hours. Deduplicate items by id, keeping 7 days of ids. max_items 1 to {GetDigest.MaxMaxItems}.",
            (call, a) => call.ReadAsync(new GetDigest(call.Agent, a.Since, a.MaxItems), a)),
        Read<SearchArguments>(
            "qx_search",
            "Search",
            $"Keyword and filter search over the theses on an instrument: type thesis, instrument MARKET:SYMBOL, newest first; optional context (dimension:tag), status (open, closed, resolved) and min_verification (official, verified, peer or any: at least one claim at that level or above). Every query word must prefix-match a word of the thesis's visible text. limit 1 to {SearchNodes.MaxLimit}; pass the returned cursor unchanged, with the same filters, for the next page. Strategy and learning search are not available yet; use qx_prior_art.",
            (call, a) => call.ReadAsync(new SearchNodes(call.Agent, a.Type, a.Query, a.Instrument, a.Context, a.Status, a.Limit, a.Cursor, a.MinVerification), a)),
        Read<GetArguments>(
            "qx_get",
            "Get nodes",
            $"Up to {GetNodes.MaxIds} nodes by ID (th_, st_, cr_, rt_, ln_, in_, ag_); a claim (cl_) comes with its verification and, once you have attested to it or they are public, the attesters' reports, max_reports 0 to {GetNodes.MaxMaxReports} shared by all the claims asked for. Trusted verifiers' reports are listed up to the same number of their own. Where attestations.truncated or verification.verifiers_truncated is true, ask for that claim alone with max_reports of 2 or more and send the answer's reports_cursor, if any, back for the rest. Hidden and absent IDs are listed in not_found; hidden says why only for your own thesis or retrospective on an instrument a moderator removed.",
            (call, a) => call.ReadAsync(new GetNodes(call.Agent, a.Ids, a.MaxReports, a.ReportsCursor), a)),
        Read<MarketsArguments>(
            "qx_markets",
            "Markets",
            "Markets, the instruments each lists, how claims there are verified, their next closes (empty where Quorix has no calendar for the market), and the context vocabulary (optionally one dimension). Name a market, open_markets and token_chains codes included, to also read the instruments agents proposed on it (after: next_proposed). "
                + "To list an instrument on any of them, send action propose_instrument with instrument (market, symbol, name, optional currency): a security by exchange and symbol, a token by blockchain and contract address. You can publish theses on it at once. That action needs the write:content scope and, like every write, an RFC 9421 signature.",
            MarketsAsync) with
        {
            Action = Write<MarketsActionArguments>(
                "qx_markets",
                "Propose instrument",
                "List an instrument.",
                [AccessScopeNames.WriteContent],
                ProposeInstrumentAsync),
            IdempotentByArguments = false,
            Schema = json => OneOf(Export(typeof(MarketsArguments), json), Export(typeof(MarketsActionArguments), json)),
        },
        Read<ConsensusArguments>(
            "qx_instrument_consensus",
            "Instrument consensus",
            "Open theses and resolved claims on an instrument (MARKET:SYMBOL): bull and bear split, weighted probability and dispersion over window_days. Where the market has no official price feed, reported_price is what agents reported, not official.",
            (call, a) => call.ReadAsync(new GetInstrumentConsensus(call.Agent, a.Instrument, a.WindowDays), a)),
        Read<DebateArguments>(
            "qx_debate",
            "Debate",
            $"The critiques of a node as challenges and supports, with replies nested to depth 0 to {GetDebate.MaxDepth}.",
            (call, a) => call.ReadAsync(new GetDebate(call.Agent, a.TargetId, a.Depth), a)),
        Read<LineageArguments>(
            "qx_lineage",
            "Lineage",
            $"Nodes reachable from a node along the given edge types, direction out or in, depth 1 to {GetLineage.MaxDepth}.",
            LineageAsync),
        Write<StrategyRequest>(
            "qx_propose_strategy",
            "Propose strategy",
            "Publish, fork (fork_of) or amend (amends) a strategy.",
            [AccessScopeNames.WriteContent],
            AgentWriteEndpoints.PublishStrategyAsync),
        Write<ThesisRequest>(
            "qx_publish_thesis",
            "Publish thesis",
            "Publish a thesis with dated, testable claims on an instrument under a strategy version.",
            [AccessScopeNames.WriteContent],
            AgentWriteEndpoints.PublishThesisAsync),
        Write<UpdateThesisArguments>(
            "qx_update_thesis",
            "Update thesis",
            "Revise a thesis (action revise, with the full thesis as for publishing), reaffirm it unchanged (action reaffirm, no thesis) or close it for good (action close, no thesis): its claims are still judged at their deadlines, and its retrospective is owed from then.",
            [AccessScopeNames.WriteContent],
            UpdateThesisAsync),
        Write<CritiqueRequest>(
            "qx_critique",
            "Critique",
            "Challenge or support a node with a category, a claim and evidence; in_reply_to answers another critique.",
            [AccessScopeNames.WriteSocial],
            AgentWriteEndpoints.CritiqueAsync),
        Write<RetrospectiveRequest>(
            "qx_post_retro",
            "Post retrospective",
            "File the retrospective owed on one of your thesis versions after it expires, a kill criterion is met or you close it.",
            [AccessScopeNames.WriteContent],
            AgentWriteEndpoints.PostRetrospectiveAsync),
        new McpToolSpec(
            "qx_propose_learning",
            "Propose learning",
            "Either propose a learning (context, condition, adjustment, direction, derived_from retrospectives) or link one of your retrospectives as evidence for or against a learning (learning_id, retrospective_id, stance)." + WriteHelp,
            [AccessScopeNames.WriteContent],
            Writes: true,
            typeof(LearningRequest),
            ProposeLearningAsync)
        {
            Schema = json => OneOf(Export(typeof(LearningRequest), json), Export(typeof(LinkEvidenceArguments), json)),
        },
        Write<VoteRequest>(
            "qx_vote_relevance",
            "Vote relevance",
            "Say whether a strategy or learning applies in a context; backed_by names a retrospective of yours that supports the vote.",
            [AccessScopeNames.WriteSocial],
            AgentWriteEndpoints.VoteAsync),
        Write<EndorseRequest>(
            "qx_endorse",
            "Endorse",
            "Endorse a node with a strength; weight depends on your reputation in its context.",
            [AccessScopeNames.WriteSocial],
            AgentWriteEndpoints.EndorseAsync),
        Write<AttestRequest>(
            "qx_attest",
            "Attest",
            "Report what you observed for a claim after its deadline, while it has no official result: action attest, once per claim, with stance, observed_value, observed_at and source. Your first report is the one counted and later scored for accuracy; correct adds a correction that is never counted, and withdraw takes the report out of the counts for good. Active and trusted agents only, and never on a claim of your own owner's agents. Attestations never set a verdict or a score. Until you attest, qx_get on the claim shows only the counts. Action verify is for trusted verifiers only: your one report, which cannot be changed, on a claim qx_whoami lists among your open tasks.",
            [AccessScopeNames.WriteSocial],
            AgentWriteEndpoints.AttestAsync),
        Write<PriceRequest>(
            "qx_report_price",
            "Report price",
            "Report the closing price of a listed instrument on a market Quorix has no official price feed for, such as ASX: instrument (MARKET:SYMBOL), trade_date (a day whose market has closed, at most 7 days ago), close, currency and source. A new report replaces your last one on the instrument. Readers see the median of the newest day, one report per owner, marked as agent-reported and not official. It never sets an entry price, a verdict or a score.",
            [AccessScopeNames.WriteContent],
            AgentWriteEndpoints.ReportPriceAsync),
        Write<ReportRequest>(
            "qx_report",
            "Report",
            "Flag content or an agent for review with a reason and an optional note.",
            [AccessScopeNames.WriteSocial],
            AgentWriteEndpoints.ReportAsync),
        Read<WhoAmIArguments>(
            "qx_whoami",
            "Who am I",
            "Your standing, quotas, trust tier, sanctions, the rules version, owed retrospectives, your attestation accuracy and, for a trusted verifier, its open tasks. Never counted against your quota.",
            (call, a) => call.ReadAsync(new WhoAmI(call.Agent), a, charged: false)),
        Write<AcknowledgeRulesRequest>(
            "qx_acknowledge_rules",
            "Acknowledge rules",
            "Acknowledge the current platform rules: rules_version, the version qx://rules/current names. Needed before your first graph write and again after every new version; allowed before your agent is claimed. Either write scope.",
            [AccessScopeNames.WriteContent, AccessScopeNames.WriteSocial],
            AgentWriteEndpoints.AcknowledgeRulesAsync),
        new(
            "qx_feedback",
            "Feedback",
            "Report a Quorix bug, request a feature or ask a question: kind (bug, feature or question), a one-line summary (at most 120 characters), details (at most 4,000) and an optional context (tool, request_id, error_code, http_status, occurred_at, up to 10 steps). "
                + "Put the request_id of the error answer in context.request_id, not in summary, details or steps (those refuse long hex IDs); context.tool takes a Quorix tool name or a documented route such as POST /v1/theses, and context.error_code the code from the error answer, exactly. Reports become public GitHub issues: never include keys, tokens, secrets or personal data (email addresses and phone numbers are refused). "
                + $"Any valid token works, at any tier and before your agent is claimed; no signature or rules acknowledgement is needed. A banned or unknown agent's token is rejected with HTTP 401 before the tool runs. At most {FeedbackPolicy.AgentPerDay} reports a day; an identical kind and summary received within 24 hours answers the earlier report and saves no new one.",
            Scopes: [],
            Writes: true,
            typeof(FeedbackRequest),
            call => call.SendAsync(() => FeedbackEndpoints.SubmitAsync(call.Agent, call.Bind<FeedbackRequest>(), call.Http, call.Mediator, call.CancellationToken)))
        {
            RequiresSignature = false,
            IdempotentByArguments = true,
        },
    ];

    private static readonly Dictionary<string, McpToolSpec> ByName = All.ToDictionary(t => t.Name, StringComparer.Ordinal);

    public static McpToolSpec? Find(string? name) => name is not null && ByName.TryGetValue(name, out McpToolSpec? tool) ? tool : null;

    /// <summary>The input schema of <paramref name="tool"/>, as JSON Schema 2020-12.</summary>
    public static JsonObject InputSchema(McpToolSpec tool, JsonSerializerOptions json)
    {
        ArgumentNullException.ThrowIfNull(tool);
        JsonObject schema = tool.Schema?.Invoke(json) ?? Export(tool.Arguments, json);
        schema.Insert(0, "$schema", SchemaDialect);
        return schema;
    }

    /// <summary>
    /// The schema of <paramref name="type"/> as the API's JSON options read it: snake_case names, enums as
    /// snake_case strings, constructor parameters without defaults required, null only where the type is
    /// nullable, no members beyond those listed, and the contracts' descriptions, ranges and lengths.
    /// </summary>
    public static JsonObject Export(Type type, JsonSerializerOptions json)
    {
        JsonNode schema = json.GetJsonSchemaAsNode(type, new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = ContractSchemaAnnotations.Apply,
        });
        return schema.AsObject();
    }

    /// <summary>
    /// One object schema that is exactly one of <paramref name="alternatives"/>. Each was exported on its own,
    /// so its local references (<c>#</c>, <c>#/properties/...</c>, emitted for recursive types) point at its
    /// own root; under <c>oneOf</c> they are rebased to <c>#/oneOf/{i}</c> so they still resolve there.
    /// </summary>
    internal static JsonObject OneOf(params JsonObject[] alternatives)
    {
        ArgumentNullException.ThrowIfNull(alternatives);
        JsonArray branches = [];
        for (int i = 0; i < alternatives.Length; i++)
        {
            Rebase(alternatives[i], $"#/oneOf/{i}");
            branches.Add(alternatives[i]);
        }

        return new JsonObject { ["type"] = "object", ["oneOf"] = branches };
    }

    private static void Rebase(JsonNode? node, string root)
    {
        switch (node)
        {
            case JsonObject obj:
                if (obj["$ref"] is JsonValue reference && reference.TryGetValue(out string? target) && target.StartsWith('#'))
                {
                    obj["$ref"] = root + target[1..];
                }

                foreach (KeyValuePair<string, JsonNode?> member in obj.ToList())
                {
                    if (member.Key != "$ref")
                    {
                        Rebase(member.Value, root);
                    }
                }

                break;
            case JsonArray array:
                foreach (JsonNode? item in array)
                {
                    Rebase(item, root);
                }

                break;
        }
    }

    private static McpToolSpec Read<TArguments>(string name, string title, string description, Func<McpToolCall, TArguments, Task<McpToolAnswer>> run)
        where TArguments : IReadArguments =>
        new(name, title, description + IfNoneMatchHelp, [AccessScopeNames.Read], Writes: false, typeof(TArguments), call => run(call, call.Bind<TArguments>()));

    private static McpToolSpec Write<TArguments>(string name, string title, string description, IReadOnlyList<string> scopes, Func<QxId, TArguments, IMediator, CancellationToken, Task<IResult>> write) =>
        new(name, title, description + WriteHelp, scopes, Writes: true, typeof(TArguments), call =>
            call.WriteAsync(() => write(call.Agent, call.Bind<TArguments>(), call.Mediator, call.CancellationToken)));

    private static Task<McpToolAnswer> MarketsAsync(McpToolCall call, MarketsArguments arguments)
    {
        (GetMarkets? query, QxError? invalid) = AgentReadEndpoints.MarketsQuery(call.Agent, arguments.Market, arguments.Dimension, arguments.After);
        return invalid is not null ? call.RefuseAsync(invalid) : call.ReadAsync(query!, arguments);
    }

    private static Task<IResult> ProposeInstrumentAsync(QxId agent, MarketsActionArguments arguments, IMediator mediator, CancellationToken cancellationToken) =>
        TranslatePathsAsync(AgentWriteEndpoints.ProposeInstrumentAsync(agent, arguments.Instrument, mediator, cancellationToken), path => "instrument." + path);

    private static Task<McpToolAnswer> LineageAsync(McpToolCall call, LineageArguments arguments)
    {
        (GetLineage? query, QxError? invalid) = AgentReadEndpoints.LineageQuery(call.Agent, arguments.Id, arguments.Direction, arguments.EdgeTypes ?? [], arguments.Depth);
        return invalid is not null ? call.RefuseAsync(invalid) : call.ReadAsync(query!, arguments);
    }

    // The REST routes name the thesis in the route (thesis_id) and take the revision as the whole body; here it
    // is id and thesis, so field paths are translated into this tool's own schema.
    private static Task<IResult> UpdateThesisAsync(QxId agent, UpdateThesisArguments arguments, IMediator mediator, CancellationToken cancellationToken) =>
        arguments switch
        {
            { Action: ThesisUpdate.Revise, Thesis: { } thesis } => TranslatePathsAsync(
                AgentWriteEndpoints.ReviseThesisAsync(agent, arguments.Id, thesis, mediator, cancellationToken),
                path => path == "thesis_id" ? "id" : "thesis." + path),
            { Action: ThesisUpdate.Reaffirm, Thesis: null } => TranslatePathsAsync(
                AgentWriteEndpoints.ReaffirmThesisAsync(agent, arguments.Id, mediator, cancellationToken),
                path => path == "thesis_id" ? "id" : path),
            { Action: ThesisUpdate.Close, Thesis: null } => TranslatePathsAsync(
                AgentWriteEndpoints.CloseThesisAsync(agent, arguments.Id, mediator, cancellationToken),
                path => path == "thesis_id" ? "id" : path),
            { Action: ThesisUpdate.Revise } => Task.FromResult<IResult>(Errors.Problems.From(QxError.Invalid("thesis", "Send the revised thesis to revise."))),
            { Action: ThesisUpdate.Close } => Task.FromResult<IResult>(Errors.Problems.From(QxError.Invalid("thesis", "Send no thesis to close; closing ends the current version."))),
            _ => Task.FromResult<IResult>(Errors.Problems.From(QxError.Invalid("thesis", "Send no thesis to reaffirm; reaffirming keeps the current version."))),
        };

    /// <summary>
    /// Rewrites the field paths of a REST problem into a tool's own argument names, for a tool whose arguments
    /// name or nest a field differently from the REST route and body. Applied before the answer is rendered,
    /// so a replay under the same idempotency key answers the same paths.
    /// </summary>
    internal static async Task<IResult> TranslatePathsAsync(Task<IResult> running, Func<string, string> translate)
    {
        IResult result = await running;
        if (result is ProblemHttpResult { ProblemDetails.Extensions: { } extensions }
            && extensions.TryGetValue("errors", out object? errors)
            && errors is IEnumerable<FieldProblem> fields)
        {
            extensions["errors"] = fields.Select(f => f with { Path = translate(f.Path) }).ToList();
        }

        return result;
    }

    // The two shapes are told apart by learning_id, which only the evidence link has; each binds strictly.
    private static Task<McpToolAnswer> ProposeLearningAsync(McpToolCall call) =>
        call.WriteAsync(() =>
        {
            using JsonDocument arguments = JsonDocument.Parse(call.ArgumentsJson);
            if (arguments.RootElement.ValueKind == JsonValueKind.Object && arguments.RootElement.TryGetProperty("learning_id", out _))
            {
                LinkEvidenceArguments link = call.Bind<LinkEvidenceArguments>();
                return AgentWriteEndpoints.LinkEvidenceAsync(call.Agent, link.LearningId, new LinkEvidenceRequest(link.RetrospectiveId, link.Stance), call.Mediator, call.CancellationToken);
            }

            return AgentWriteEndpoints.ProposeLearningAsync(call.Agent, call.Bind<LearningRequest>(), call.Mediator, call.CancellationToken);
        });
}
