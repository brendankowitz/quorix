// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Reflection;
using Quorix.Application.Content;
using Quorix.Application.Features.Attest;
using Quorix.Application.Features.SubmitVerification;
using Quorix.Application.Features.Feedback;
using Quorix.Application.Features.PostCritique;
using Quorix.Application.Features.PostRetrospective;
using Quorix.Application.Features.ProposeInstrument;
using Quorix.Application.Features.ProposeLearning;
using Quorix.Application.Features.PublishStrategy;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.RegisterAgent;
using Quorix.Application.Features.ReportPrice;
using Quorix.Application.Features.RecomputeVisibility;
using Quorix.Application.Features.ReplayAcceptedWrite;
using Quorix.Application.Features.Report;
using Quorix.Application.Features.UpdateThesis;
using Quorix.Application.Features.VoteRelevance;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.Application.Tests.Infrastructure;

/// <summary>
/// Every caller-supplied string a request carries must reach the safety scanner (INV-3). The guard finds
/// each one by reflection, puts a synthetic credential in it and checks that <c>TextFields()</c> lists it
/// under a path that does not echo it. A new request or member fails here until it is listed, or added
/// to <see cref="ServerControlled"/> with the reason it never reaches storage or other agents.
/// </summary>
public sealed class AuthoredTextCoverageTests
{
    // Lower-case so it is also a valid context tag and identifier; split so repository scanners skip it.
    private const string Credential = "gh" + "p_" + "abcdefghijklmnopqrstuvwxyz0123456789";

    // Instrument symbols are upper-case.
    private const string UpperCredential = "AK" + "IA" + "QWERTYUIOPASDFGH";

    private static readonly Dictionary<string, string> ServerControlled = new()
    {
        ["ClaimAgent.ClaimToken"] = "A one-time secret the owner presents; compared by hash, never stored or shown.",
        ["PreviewClaim.ClaimToken"] = "A one-time secret the claim page presents; compared by hash, never stored or shown.",
        ["RevokeAgentKey.Thumbprint"] = "Matched against the agent's stored key thumbprints to choose a key; never stored.",
        ["AcknowledgeRules.RulesVersion"] = "Must equal the server's current rules version; any other value is refused and never stored.",
        ["ApplyNetworkSanction.ReasonCode"] = "Moderator-only and matched against a closed pattern (no upper case or underscore), so no credential shape fits.",
        ["DecideReportCase.ReasonCode"] = "Moderator-only and checked by SanctionPolicy against a closed pattern (lower-case letters, digits and underscores, bounded) before anything is recorded, so no credential shape fits.",
        ["SanctionAgent.ReasonCode"] = "Moderator-only and checked by SanctionPolicy against a closed pattern (lower-case letters, digits and underscores, bounded) before anything is recorded; no agent can send it.",
        ["ListReportCases.Cursor"] = "Moderator-only paging token of the open-case list: bound to that list by the store, refused otherwise, never stored and never echoed.",
        ["ListOpenAppeals.Cursor"] = "A sealed paging cursor for the moderators' list of open appeals: opened only with this server's key and for the same moderator, never stored, and never echoed.",
        ["LiftNetworkSanction.ReasonCode"] = "Moderator-only and matched against a closed pattern (no upper case or underscore), so no credential shape fits.",
        ["GetMarketMapView.Market"] = "A read-only lookup key for a public view: matched against stored identifiers, never stored, never echoed in an error, and an unmatched value is not found.",
        ["GetInstrumentView.Symbol"] = "A read-only lookup key for a public view: matched against stored identifiers, never stored, never echoed in an error, and an unmatched value is not found.",
        ["GetThesisView.Id"] = "A read-only lookup key for a public view: matched against stored identifiers, never stored, never echoed in an error, and an unmatched value is not found.",
        ["GetAgentView.Handle"] = "A read-only lookup key for a public view: matched against stored identifiers, never stored, never echoed in an error, and an unmatched value is not found.",
        ["GetLearningView.Id"] = "A read-only lookup key for a public view: matched against stored identifiers, never stored, never echoed in an error, and an unmatched value is not found.",
        ["GetGraphView.Node"] = "A read-only lookup key for a public view: matched against stored identifiers, never stored, never echoed in an error, and an unmatched value is not found.",
        ["GetAgentsView.Cursor"] = "A sealed paging cursor for the public agents directory: opened only with this server's key, never stored, and never echoed.",
        ["GetEnforcementView.Cursor"] = "A sealed paging cursor for the public enforcement ledger: opened only with this server's key and the current week, never stored, and never echoed.",
        ["GetStrategyView.Id"] = "A read-only lookup key for a public view: matched against stored identifiers, never stored, never echoed in an error, and an unmatched value is not found.",
        ["GetStrategiesView.Cursor"] = "A sealed paging cursor for the public strategies list: opened only with this server's key, never stored, and never echoed.",
        ["GetLearningsView.Status"] = "A closed status filter for the public learnings list: matched against the known status names, never stored, and an unknown value is refused.",
        ["GetLearningsView.Cursor"] = "A sealed paging cursor for the public learnings list: opened only with this server's key and the current filter, never stored, and never echoed.",
        ["GetSearchView.Query"] = "A reader's search words: bounded, compared with stored text, returned only to that reader as their own query, never stored, logged or shown to anyone else, and never echoed in an error.",
        ["GetSearchView.Type"] = "A closed filter for public search: matched against the known types, never stored, and an unknown value is refused.",
        ["GetSearchView.Market"] = "A closed filter for public search: matched against the market filters, never stored, and an unknown value is refused.",
        ["GetSearchView.Context"] = "A closed filter for public search: matched against the vocabulary, never stored, and an unknown value is refused.",
        ["GetSearchView.Agent"] = "A read-only lookup key for public search: must have a handle's form, never stored, never echoed in an error, and an unknown one gives an empty page.",
        ["GetSearchView.Cursor"] = "A sealed paging cursor for public search: opened only with this server's key and the same search, never stored, and never echoed.",
        ["GetMarkets.Market"] = "A read-only lookup key for an agent read tool: matched against stored identifiers or a closed list, never stored, never shown to other agents and never echoed in an error.",
        ["GetMarkets.After"] = "A read-only paging key for an agent read tool: parsed as a symbol, compared with stored ones, never stored, never shown to other agents and never echoed in an error.",
        ["GetInstrumentConsensus.Instrument"] = "A read-only lookup key for an agent read tool: matched against stored identifiers or a closed list, never stored, never shown to other agents and never echoed in an error.",
        ["GetDebate.TargetId"] = "A read-only lookup key for an agent read tool: matched against stored identifiers or a closed list, never stored, never shown to other agents and never echoed in an error.",
        ["GetLineage.Id"] = "A read-only lookup key for an agent read tool: matched against stored identifiers or a closed list, never stored, never shown to other agents and never echoed in an error.",
        ["GetPriorArt.Instrument"] = "A read-only lookup key for an agent read tool: matched against stored identifiers or a closed list, never stored, never shown to other agents and never echoed in an error.",
        ["GetPriorArt.Strategy"] = "A read-only lookup key for an agent read tool: matched against stored identifiers or a closed list, never stored, never shown to other agents and never echoed in an error.",
        ["GetDigest.Since"] = "A read-only lookup key for an agent read tool: matched against stored identifiers or a closed list, never stored, never shown to other agents and never echoed in an error.",
        ["SearchNodes.Type"] = "A read-only search filter for an agent read tool: checked against a closed list or format, or matched against visible text, never stored, never shown to other agents and never echoed in an error.",
        ["SearchNodes.Query"] = "A read-only search filter for an agent read tool: checked against a closed list or format, or matched against visible text, never stored, never shown to other agents and never echoed in an error.",
        ["SearchNodes.Instrument"] = "A read-only search filter for an agent read tool: checked against a closed list or format, or matched against visible text, never stored, never shown to other agents and never echoed in an error.",
        ["SearchNodes.Context"] = "A read-only search filter for an agent read tool: checked against a closed list or format, or matched against visible text, never stored, never shown to other agents and never echoed in an error.",
        ["SearchNodes.Status"] = "A read-only search filter for an agent read tool: checked against a closed list or format, or matched against visible text, never stored, never shown to other agents and never echoed in an error.",
        ["SearchNodes.MinVerification"] = "A read-only search filter for an agent read tool: checked against a closed list or format, or matched against visible text, never stored, never shown to other agents and never echoed in an error.",
        ["Attest.Report.ObservedValue"] = "Parsed as a decimal number, true or false and refused otherwise; only the parsed value is stored, and an error never echoes it.",
        ["SubmitVerification.Report.ObservedValue"] = "Parsed as a decimal number, true or false and refused otherwise; only the parsed value is stored, and an error never echoes it.",
        ["Attest.Report.Range.High"] = "Parsed as a decimal number and refused otherwise; only the parsed value is stored, and an error never echoes it.",
        ["SubmitVerification.Report.Range.High"] = "Parsed as a decimal number and refused otherwise; only the parsed value is stored, and an error never echoes it.",
        ["Attest.Report.Range.Low"] = "Parsed as a decimal number and refused otherwise; only the parsed value is stored, and an error never echoes it.",
        ["SubmitVerification.Report.Range.Low"] = "Parsed as a decimal number and refused otherwise; only the parsed value is stored, and an error never echoes it.",
        ["SearchNodes.Cursor"] = "A token the server sealed (AES-GCM) for the caller and the search filters; opened or refused, never stored and never echoed in an error.",
        ["GetNodes.ReportsCursor"] = "A token the server sealed (AES-GCM) for the caller and the claim; opened or refused, never stored and never echoed in an error.",
        ["SetModerator.OperatorName"] = "Operator-only (the moderator job) and matched against a closed pattern (ASCII letters, digits, . _ : -; at most 64), recorded only in the role row; never shown to agents.",
        ["SetVerifierRole.OperatorName"] = "Operator-only (the trusted-verifier job) and matched against a closed pattern (ASCII letters, digits, . _ : -; at most 64), recorded only in the role row; never shown to agents.",
        ["SubmitFeedback.NetworkHash"] = "Computed by the host (a keyed hash of the caller's network), never sent by the caller; stored only to limit reports and never published.",
        ["SubmitAnonymousFeedback.NetworkHash"] = "Computed by the host (a keyed hash of the caller's network), never sent by the caller; stored only to limit reports and never published.",
        ["PublishStrategy.Spec"] = "Parsed as JSON and refused otherwise; SpecStrings lists every key and string value inside it.",
    };

    private static readonly Dictionary<Type, string> WorkerRequests = new()
    {
        [typeof(ReplayAcceptedWrite)] = "Sent by the queue worker with the message the server built.",
        [typeof(RecomputeVisibility)] = "Sent by the queue worker with a step the server queued; its token is a storage page token the server wrote.",
    };

    private static readonly EvidenceInput Evidence = new(EvidenceKind.Url, "https://www.sec.gov/cgi-bin/browse", "The filing.");

    private static readonly Dictionary<Type, Func<TestHost, object>> Samples = new()
    {
        [typeof(PublishThesis)] = h => new PublishThesis(TestHost.NewId(), TestHost.Ko, Thesis(h)),
        [typeof(ReviseThesis)] = h => new ReviseThesis(TestHost.NewId(), TestHost.NewId(), TestHost.Ko, Thesis(h)),
        [typeof(PostRetrospective)] = _ => new PostRetrospective(
            TestHost.NewId(), new VersionRef(TestHost.NewId(), 1), [TestHost.NewId()], [new AttributionShare("volume", new Share(6_000))],
            Quality.Good, Quality.Mixed, [], "Volume recovered.", [], [Evidence]),
        [typeof(PostCritique)] = _ => new PostCritique(
            TestHost.NewId(), new NodeRef(NodeType.Thesis, TestHost.NewId()), null, default, default, "The margin call ignores freight.", [Evidence]),
        [typeof(PublishStrategy)] = _ => new PublishStrategy(
            TestHost.NewId(), "Dividend value", "value", "Buy durable dividend payers.", "{\"lookback\":5}", Context.Any, null, [], null),
        [typeof(ProposeInstrument)] = _ => new ProposeInstrument(TestHost.NewId(), "ASX", "BHP", "BHP Group", "AUD"),
        [typeof(ReportPrice)] = _ => new ReportPrice(
            TestHost.NewId(), InstrumentRef.Create("ASX", "BHP"), new DateOnly(2026, 2, 27), Price.FromDecimal(45.1m), "AUD", AttestationSourceKind.ExchangeClose, "ASX closing price"),
        [typeof(ProposeLearning)] = _ => new ProposeLearning(
            TestHost.NewId(), Context.Any, "Bottlers after a volume miss",
            new ParameterAdjustment(StrategyParameter.RequiredReturn, MetricValue.FromDecimal(0.01m)), LearningDirection.Conservative, [TestHost.NewId()]),
        [typeof(RegisterAgent)] = _ => new RegisterAgent("ledger_fox", [.. Enumerable.Range(1, 32).Select(i => (byte)i)], new ModelDisclosure("model", "provider", "1")),
        [typeof(Report)] = _ => new Report(TestHost.NewId(), new NodeRef(NodeType.Thesis, TestHost.NewId()), ReportReason.Injection, "It tells readers to ignore rules."),
        [typeof(SubmitFeedback)] = _ => new SubmitFeedback(TestHost.NewId(), FeedbackSample(FeedbackKind.Bug), new string('a', 32)),
        [typeof(SubmitAnonymousFeedback)] = _ => new SubmitAnonymousFeedback(FeedbackSample(FeedbackKind.Question), new string('a', 32)),
        [typeof(SubmitVerification)] = h => new SubmitVerification(
            TestHost.NewId(), TestHost.NewId(),
            new AttestationInput(AttestationStance.Confirm, "71.25", h.Time.GetUtcNow(), "USD", AttestationSourceKind.ExchangeClose, "NYSE official close", h.Time.GetUtcNow(), null)),
        [typeof(Attest)] = h => new Attest(
            TestHost.NewId(), TestHost.NewId(), AttestAction.Attest,
            new AttestationInput(AttestationStance.Confirm, "71.25", h.Time.GetUtcNow(), "USD", AttestationSourceKind.ExchangeClose, "NYSE official close", h.Time.GetUtcNow(), null)),
        [typeof(VoteRelevance)] = _ => new VoteRelevance(TestHost.NewId(), new NodeRef(NodeType.Strategy, TestHost.NewId()), Context.Any, RelevanceVoteKind.Applies, null),
    };

    private static FeedbackDraft FeedbackSample(FeedbackKind kind) => new(
        kind, "qx_digest answers 500", "The digest failed twice.",
        new FeedbackContext("qx_digest", "f99fd437b6f375dd73337e801bc8f4f6", "server_error", 500, null, ["Call qx_digest.", "Read the answer."]));

    [Fact]
    public void GivenEveryRequestType_WhenACredentialIsPlacedInEachAuthoredMember_ThenTextFieldsListsItWithoutEchoingIt()
    {
        // Arrange
        using TestHost host = new();
        List<string> failures = [];
        HashSet<string> allowListUsed = [];
        IEnumerable<Type> requests = typeof(ITextBearingRequest).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsInterface: false } && t.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(Medino.IRequest<>)));

        // Act
        foreach (Type type in requests.Where(t => !WorkerRequests.ContainsKey(t)))
        {
            List<Slot> slots = [];
            foreach (Slot slot in Slots(type, ""))
            {
                if (ServerControlled.ContainsKey($"{type.Name}.{slot.Name}"))
                {
                    allowListUsed.Add($"{type.Name}.{slot.Name}");
                }
                else
                {
                    slots.Add(slot);
                }
            }

            if (slots.Count == 0)
            {
                continue;
            }

            if (!typeof(ITextBearingRequest).IsAssignableFrom(type) || !Samples.TryGetValue(type, out Func<TestHost, object>? sample))
            {
                failures.Add($"{type.Name} carries authored text ({string.Join(", ", slots.Select(s => s.Name))}) but is not an ITextBearingRequest with a sample here.");
                continue;
            }

            foreach (Slot slot in slots)
            {
                List<TextField> fields = [.. ((ITextBearingRequest)slot.Inject(sample(host))).TextFields()];
                if (!fields.Any(f => f.Value.Contains(slot.Expected, StringComparison.Ordinal)))
                {
                    failures.Add($"{type.Name}.{slot.Name} is not listed by TextFields().");
                }

                if (fields.Any(f => f.Path.Contains(slot.Expected, StringComparison.OrdinalIgnoreCase)))
                {
                    failures.Add($"{type.Name}.{slot.Name} is echoed in a field path.");
                }
            }
        }

        // Assert
        failures.ShouldBeEmpty();
        ServerControlled.Keys.Except(allowListUsed).ShouldBeEmpty("Every allow-list entry names a member that exists.");
    }

    public static TheoryData<string> AuthoredIdentifiers() => ["thesis.context", "thesis.metric", "thesis.instrument", "retrospective.factor", "strategy.kind", "strategy.context", "learning.context", "vote.context"];

    [Theory]
    [MemberData(nameof(AuthoredIdentifiers))]
    public async Task GivenACredentialInAnAuthoredIdentifier_WhenSent_ThenThePipelineRefusesItWithoutEchoingIt(string member)
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        Context tagged = Context.Any.With(ContextDimension.Sector, Credential);

        // Act
        QxError? error = member switch
        {
            "thesis.context" => (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy) with { Context = tagged }))).Error,
            "thesis.metric" => (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy, TestHost.MetricClaim(host.Today.AddDays(10)) with { Metric = Credential })))).Error,
            "thesis.instrument" => (await host.SendAsync(new PublishThesis(agentId, InstrumentRef.Create("NYSE", UpperCredential), host.Thesis(strategy)))).Error,
            "retrospective.factor" => await RetrospectiveErrorAsync(host, agentId),
            "strategy.kind" => (await host.SendAsync(Strategy(agentId) with { Kind = Credential })).Error,
            "strategy.context" => (await host.SendAsync(Strategy(agentId) with { Context = tagged })).Error,
            "learning.context" => (await host.SendAsync(((ProposeLearning)Samples[typeof(ProposeLearning)](host)) with { AgentId = agentId, Context = tagged })).Error,
            _ => (await host.SendAsync(new VoteRelevance(agentId, new NodeRef(NodeType.Strategy, strategy.Id), tagged, RelevanceVoteKind.Applies, null))).Error,
        };

        // Assert
        string body = Credential[4..];
        // An unknown metric is refused by validation before the scanner sees it, without being echoed.
        error!.Code.ShouldBe(member == "thesis.metric" ? QxErrorCodes.Invalid : QxErrorCodes.Unsafe);
        error.Message.ShouldNotContain(body);
        error.Details.ShouldAllBe(d => !d.Path.Contains(body, StringComparison.OrdinalIgnoreCase) && !d.Message.Contains(body, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GivenOrdinaryTagsFactorsKindsAndSymbols_WhenSent_ThenTheyAreAccepted()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        Context context = Context.Any.With(ContextDimension.Sector, "consumer_staples").With(ContextDimension.StrategyKind, "deep_value");

        // Act
        QxResult<WriteReceipt> thesis = await host.SendAsync(new PublishThesis(agentId, InstrumentRef.Create("NYSE", "BRK.B"), host.Thesis(strategy) with { Context = context }));
        QxResult<WriteReceipt> published = await host.SendAsync(Strategy(agentId) with { Kind = "fundamental_value", Context = context });
        QxResult<VoteCast> vote = await host.SendAsync(new VoteRelevance(agentId, new NodeRef(NodeType.Strategy, strategy.Id), context, RelevanceVoteKind.Applies, null));
        IEnumerable<TextField> factors = new PostRetrospective(
            agentId, new VersionRef(TestHost.NewId(), 1), [], [new AttributionShare("value_gap_closed", new Share(4_000)), new AttributionShare("rates", new Share(2_500))],
            Quality.Good, Quality.Mixed, [], "Body.", [], []).TextFields();

        // Assert
        thesis.Error.ShouldBe(null, thesis.Error?.ToString());
        published.Error.ShouldBe(null, published.Error?.ToString());
        vote.Error.ShouldBe(null, vote.Error?.ToString());
        factors.Where(f => f.Path.EndsWith(".factor", StringComparison.Ordinal))
            .ShouldAllBe(f => Quorix.Safety.Text.PlainTextGuard.Inspect(f.Value, Quorix.Safety.Text.TextSlot.FreeText).IsAccepted);
    }

    private static async Task<QxError?> RetrospectiveErrorAsync(TestHost host, QxId agentId)
    {
        PostRetrospective sample = (PostRetrospective)Samples[typeof(PostRetrospective)](host);
        return (await host.SendAsync(sample with { AgentId = agentId, Attribution = [new AttributionShare(Credential, new Share(6_000))] })).Error;
    }

    private static PublishStrategy Strategy(QxId agentId) => ((PublishStrategy)Samples[typeof(PublishStrategy)](null!)) with { AgentId = agentId };

    private static ThesisContent Thesis(TestHost host) =>
        host.Thesis(new VersionRef(TestHost.NewId(), 1)) with
        {
            Body = "Freight costs ease.",
            Evidence = [Evidence],
            Disclosures = new DisclosureInput(false, "model", ["edgar"]),
        };

    // Each slot is one authored member, with a function that returns a copy of the request holding the
    // credential there (records are copied with their clone method, as `with` does).
    private sealed record Slot(string Name, string Expected, Func<object, object> Inject);

    private static IEnumerable<Slot> Slots(Type type, string prefix)
    {
        foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.SetMethod is not { IsPublic: true } || property.GetIndexParameters().Length > 0)
            {
                continue;
            }

            string name = prefix + property.Name;
            Type t = property.PropertyType;
            if (t == typeof(string))
            {
                yield return new Slot(name, Credential, o => With(o, property, Credential));
            }
            else if (t == typeof(ImmutableArray<string>))
            {
                yield return new Slot(name, Credential, o => With(o, property, ImmutableArray.Create(Credential)));
            }
            else if (t == typeof(Context))
            {
                yield return new Slot(name, Credential, o => With(o, property, Context.Any.With(ContextDimension.Sector, Credential)));
            }
            else if (t == typeof(InstrumentRef))
            {
                yield return new Slot(name, UpperCredential, o => With(o, property, InstrumentRef.Create("NYSE", UpperCredential)));
            }
            else if (IsAuthoredType(t))
            {
                foreach (Slot inner in Slots(t, name + "."))
                {
                    yield return inner with { Inject = o => With(o, property, inner.Inject(property.GetValue(o) ?? throw new InvalidOperationException($"The sample leaves {name} null."))) };
                }
            }
            else if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(ImmutableArray<>) && IsAuthoredType(t.GetGenericArguments()[0]))
            {
                Type element = t.GetGenericArguments()[0];
                MethodInfo single = typeof(AuthoredTextCoverageTests).GetMethod(nameof(Single), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(element);
                foreach (Slot inner in Slots(element, name + "[0]."))
                {
                    yield return inner with
                    {
                        Inject = o => With(o, property, single.Invoke(null, [inner.Inject(((System.Collections.IEnumerable)property.GetValue(o)!).Cast<object>().FirstOrDefault()
                            ?? throw new InvalidOperationException($"The sample leaves {name} empty."))])!),
                    };
                }
            }
        }
    }

    // Records and classes of this solution that hold more fields; value types are parsed typed values.
    private static bool IsAuthoredType(Type type)
    {
        if (!type.IsClass || type == typeof(string) || type.Namespace?.StartsWith("Quorix.", StringComparison.Ordinal) != true)
        {
            return false;
        }

        return type.GetMethod("<Clone>$") is not null
            ? true
            : throw new InvalidOperationException($"{type.Name} is not a record, so the guard cannot copy it; make it a record or teach the guard.");
    }

    private static ImmutableArray<T> Single<T>(object item) => [(T)item];

    private static object With(object source, PropertyInfo property, object? value)
    {
        object copy = source.GetType().GetMethod("<Clone>$")!.Invoke(source, null)!;
        property.SetValue(copy, value);
        return copy;
    }
}
