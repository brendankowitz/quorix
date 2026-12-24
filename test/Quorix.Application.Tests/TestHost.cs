// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Medino;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Quorix.Application.Configuration;
using Quorix.Application.Content;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.RecomputeVisibility;
using Quorix.Application.Infrastructure;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Learnings;
using Quorix.Application.Markets;
using Quorix.Application.Reads;
using Quorix.Application.Resolutions;
using Quorix.Application.Results;
using Quorix.Application.Tests.Fakes;
using Quorix.DataLayer.InMemory;
using Quorix.DataLayer.InMemory.Queues;
using Quorix.DataLayer.InMemory.Stores;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;
using Quorix.Markets;

namespace Quorix.Application.Tests;

/// <summary>
/// The application module wired to in-memory fakes and a fake clock. Each <see cref="SendAsync{TResponse}"/>
/// runs in its own lifetime scope, as a request or a queue message would.
/// </summary>
internal sealed class TestHost : IDisposable
{
    public const string RulesVersion = "2026-01";

    public static readonly DateTimeOffset Start = new(2026, 3, 2, 15, 0, 0, TimeSpan.Zero);

    public static readonly InstrumentRef Ko = InstrumentRef.Create("NYSE", "KO");

    private readonly IContainer _container;

    public TestHost(Action<ContainerBuilder>? configure = null)
    {
        Agents = new FakeAgentStore(ClaimTickets);
        InMemoryDatabase jobs = new(Time);
        Database = jobs;
        VisibilityOutbox = new InMemoryVisibilityOutbox(jobs);
        Checkpoints = new InMemoryJobCheckpointStore(jobs);
        Visibility = new InMemoryVisibilityQueue(Time);
        TrackRecords = new InMemoryTrackRecordStore(jobs);
        Directions = new InMemoryDirectionStore(jobs);
        LearningEvidence = new InMemoryLearningEvidenceStore(jobs);
        Attestations = new HookedAttestationStore(new InMemoryAttestationStore(jobs));
        AttestationAccuracy = new InMemoryAttestationAccuracyStore(jobs);
        Verifiers = new HookedVerifierStore(new InMemoryVerifierStore(jobs));
        VerifierRecords = new InMemoryVerifierRecordStore(jobs);
        ContentQuarantines = new InMemoryContentQuarantineStore(jobs);
        LearningList = new InMemoryLearningListStore(jobs);
        AgentList = new InMemoryAgentListStore(jobs);
        SearchWords = new InMemorySearchWordStore(jobs);
        Leaderboards = new InMemoryLeaderboardStore(jobs);
        StrategyList = new InMemoryStrategyListStore(jobs);
        EnforcementList = new FakeEnforcementListStore(jobs);
        HashKeys = new FakeHashKeyStore(jobs);
        ReportCases = new InMemoryReportCaseStore(jobs);
        Maintenance = new InMemoryMaintenanceStore(jobs);
        Feedback = new InMemoryFeedbackStore(jobs);
        Instruments = new InMemoryInstrumentStore(jobs);
        ReportedPrices = new InMemoryReportedPriceStore(jobs);
        OwnerCredentials = new InMemoryOwnerCredentialStore(jobs);
        Moderators = new InMemoryModeratorStore(jobs);
        Owners = new FakeOwnerStore(Agents);
        Theses.Clock = Time;
        Content.Clock = Time;
        Enforcement.Clock = Time;
        ContainerBuilder builder = new();
        builder.RegisterModule<ApplicationModule>();
        builder.RegisterInstance(Time).As<TimeProvider>();
        builder.RegisterInstance(new QxIdGeneratorOptions { InstanceId = 1 });
        builder.RegisterInstance(new RulesOptions { CurrentVersion = RulesVersion });
        builder.RegisterInstance(new OnboardingOptions { ClaimPage = new Uri("https://quorix.example/claim") });
        builder.RegisterInstance(new MarketCatalog());
        builder.RegisterInstance(new CursorProtector(System.Security.Cryptography.RandomNumberGenerator.GetBytes(CursorProtector.KeyLength), System.Security.Cryptography.RandomNumberGenerator.GetBytes(CursorProtector.KeyLength)));
        builder.RegisterInstance(Deadlines).As<IClaimDeadlines>();
        builder.RegisterInstance(Vocabulary).As<IServerVocabulary>();
        builder.Register(_ => new MarketRegistry([new UsEquityResolver(UsEquityResolver.Nyse, Prices), new CryptoSpotResolver(Prices)])).SingleInstance();
        builder.RegisterInstance(Agents).As<IAgentStore>();
        builder.RegisterInstance(ClaimTickets).As<IAgentClaimStore>();
        builder.RegisterInstance(Owners).As<IOwnerStore>();
        builder.RegisterInstance(OwnerCredentials).As<IOwnerCredentialStore>();
        builder.RegisterInstance(Moderators).As<IModeratorStore>();
        builder.RegisterInstance(Theses).As<IThesisStore>();
        builder.RegisterInstance(Strategies).As<IStrategyStore>();
        builder.RegisterInstance(Content).As<IContentStore>();
        builder.RegisterInstance(Learnings).As<ILearningStore>();
        builder.RegisterInstance(LearningList).As<ILearningListStore>();
        builder.RegisterInstance(AgentList).As<IAgentListStore>();
        builder.RegisterInstance(SearchWords).As<ISearchWordStore>();
        builder.RegisterInstance(Leaderboards).As<ILeaderboardStore>();
        builder.RegisterInstance(StrategyList).As<IStrategyListStore>();
        builder.RegisterInstance(EnforcementList).As<IEnforcementListStore>();
        builder.RegisterInstance(HashKeys).As<IHashKeyStore>();
        builder.RegisterInstance(Edges).As<IEdgeStore>();
        builder.RegisterInstance(Votes).As<IVoteStore>();
        builder.RegisterInstance(Endorsements).As<IEndorsementStore>();
        builder.RegisterInstance(Enforcement).As<IEnforcementStore>();
        builder.RegisterInstance(ContentQuarantines).As<IContentQuarantineStore>();
        builder.RegisterInstance(Quotas).As<IQuotaStore>();
        builder.RegisterInstance(DueClaims).As<IDueClaimStore>();
        builder.RegisterInstance(Accepted).As<IAcceptedQueue>();
        builder.RegisterInstance(Log).As<ITransparencyLog>();
        builder.RegisterInstance(RulesAcknowledgements).As<IRulesAcknowledgementStore>();
        builder.RegisterInstance(Reports).As<IReportStore>();
        builder.RegisterInstance(Instruments).As<IInstrumentStore>();
        builder.RegisterInstance(ReportedPrices).As<IReportedPriceStore>();
        builder.RegisterInstance(ReportCases).As<IReportCaseStore>();
        builder.RegisterInstance(NetworkSanctions).As<INetworkSanctionStore>();
        builder.RegisterInstance(VisibilityOutbox).As<IVisibilityOutbox>();
        builder.RegisterInstance(Checkpoints).As<IJobCheckpointStore>();
        builder.RegisterInstance(Visibility).As<IVisibilityQueue>();
        builder.RegisterInstance(TrackRecords).As<ITrackRecordStore>();
        builder.RegisterInstance(Directions).As<IDirectionStore>();
        builder.RegisterInstance(LearningEvidence).As<ILearningEvidenceStore>();
        builder.RegisterInstance(Attestations).As<IAttestationStore>();
        builder.RegisterInstance(AttestationAccuracy).As<IAttestationAccuracyStore>();
        builder.RegisterInstance(Verifiers).As<IVerifierStore>();
        builder.RegisterInstance(VerifierRecords).As<IVerifierRecordStore>();
        builder.RegisterInstance(Maintenance).As<IMaintenanceStore>();
        builder.RegisterInstance(Feedback).As<IFeedbackStore>();
        builder.RegisterGeneric(typeof(NullLogger<>)).As(typeof(ILogger<>)).SingleInstance();
        configure?.Invoke(builder);
        _container = builder.Build();
    }

    public FakeTimeProvider Time { get; } = new(Start);

    public FakeClaimDeadlines Deadlines { get; } = new();

    /// <summary>A few of the API's tool names, routes and codes; the API reads the real ones from what it serves.</summary>
    public FixedServerVocabulary Vocabulary { get; } = new(
        ["qx_digest", "qx_publish_thesis", "qx_feedback"],
        ["/v1/feedback", "POST /v1/feedback", "POST /v1/theses", "POST /v1/theses/{thesisId}/revise"],
        [.. FixedServerVocabulary.ApplicationErrorCodes, "server_error", "unauthorized", "invalid_client"]);

    /// <summary>Closes for NYSE and CRYPTO instruments, licensed for display unless a test registers otherwise.</summary>
    public InMemoryPriceSource Prices { get; } = new("test", new PriceLicence(Display: true, Derived: true));

    public FakeAgentStore Agents { get; }

    public FakeAgentClaimStore ClaimTickets { get; } = new();

    public FakeOwnerStore Owners { get; }

    public InMemoryOwnerCredentialStore OwnerCredentials { get; }

    public InMemoryModeratorStore Moderators { get; }

    public FakeThesisStore Theses { get; } = new();

    public FakeStrategyStore Strategies { get; } = new();

    public FakeContentStore Content { get; } = new();

    public FakeLearningStore Learnings { get; } = new();

    public InMemoryLearningListStore LearningList { get; }

    public InMemoryAgentListStore AgentList { get; }

    public InMemorySearchWordStore SearchWords { get; }

    public InMemoryLeaderboardStore Leaderboards { get; }

    public InMemoryStrategyListStore StrategyList { get; }

    public FakeEnforcementListStore EnforcementList { get; }

    public FakeHashKeyStore HashKeys { get; }

    public FakeEdgeStore Edges { get; } = new();

    public FakeVoteStore Votes { get; } = new();

    public FakeEndorsementStore Endorsements { get; } = new();

    public FakeEnforcementStore Enforcement { get; } = new();

    public InMemoryContentQuarantineStore ContentQuarantines { get; }

    public FakeQuotaStore Quotas { get; } = new();

    public FakeDueClaimStore DueClaims { get; } = new();

    public FakeAcceptedQueue Accepted { get; } = new();

    public FakeTransparencyLog Log { get; } = new();

    public FakeRulesAcknowledgementStore RulesAcknowledgements { get; } = new();

    public FakeReportStore Reports { get; } = new();

    public InMemoryReportCaseStore ReportCases { get; }

    public FakeNetworkSanctionStore NetworkSanctions { get; } = new();

    /// <summary>The in-memory adapter's outbox, checkpoints and queue: the visibility walk needs a queue it can drain.</summary>
    public InMemoryVisibilityOutbox VisibilityOutbox { get; }

    public InMemoryJobCheckpointStore Checkpoints { get; }

    public InMemoryVisibilityQueue Visibility { get; }

    /// <summary>The in-memory database behind the adapter stores above.</summary>
    public InMemoryDatabase Database { get; }

    /// <summary>The in-memory adapter's maintained aggregates: track-record tallies, direction summaries and learning evidence.</summary>
    public InMemoryTrackRecordStore TrackRecords { get; }

    public InMemoryDirectionStore Directions { get; }

    public InMemoryLearningEvidenceStore LearningEvidence { get; }

    public HookedAttestationStore Attestations { get; }

    public InMemoryAttestationAccuracyStore AttestationAccuracy { get; }

    public HookedVerifierStore Verifiers { get; }

    public InMemoryVerifierRecordStore VerifierRecords { get; }

    /// <summary>The maintenance switch (publishing paused) and the aggregates clearing.</summary>
    public InMemoryMaintenanceStore Maintenance { get; }

    public InMemoryFeedbackStore Feedback { get; }

    public InMemoryInstrumentStore Instruments { get; }

    public InMemoryReportedPriceStore ReportedPrices { get; }

    public ILifetimeScope Root => _container;

    /// <summary>
    /// Runs every visible visibility step through the mediator, one scope per message as the worker does, until
    /// the queue is empty; completes each that succeeds. Returns how many steps ran.
    /// </summary>
    public async Task<int> DrainVisibilityAsync(int maxSteps = 10_000)
    {
        int steps = 0;
        while (true)
        {
            IReadOnlyList<QueueMessage<VisibilityWork>> received = await Visibility.ReceiveAsync(32, TimeSpan.FromMinutes(5), TestContext.Current.CancellationToken);
            if (received.Count == 0)
            {
                return steps;
            }

            foreach (QueueMessage<VisibilityWork> message in received)
            {
                QxResult<VisibilityStep> result = await SendAsync(new RecomputeVisibility(message.Body));
                if (!result.IsSuccess)
                {
                    throw new InvalidOperationException(result.Error!.ToString());
                }

                await Visibility.CompleteAsync(message, TestContext.Current.CancellationToken);
                if (++steps > maxSteps)
                {
                    throw new InvalidOperationException("The visibility walk did not finish.");
                }
            }
        }
    }

    private int _seeded;

    public async Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request)
    {
        await using ILifetimeScope scope = _container.BeginLifetimeScope();
        return await scope.Resolve<IMediator>().SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>Gives an agent to a new owner, as only an operator can: no API moves an agent.</summary>
    public async Task MoveAgentAsync(QxId agentId)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Versioned<Agent> stored = (await Agents.GetAsync(agentId, ct))!;
        QxId owner = NewId();
        await Owners.CreateAsync(new Owner(owner, $"Owner of {agentId}", IdentityVerified: false, Time.GetUtcNow()), ct);
        await Agents.UpdateAsync(stored.Value.WithOwner(owner, Time.GetUtcNow()), stored.Version, ct);
    }

    /// <summary>Seeds an owner and a claimed, rules-acknowledged agent of the given tier.</summary>
    public async Task<(QxId AgentId, QxId OwnerId)> SeedAgentAsync(TrustTier tier = TrustTier.Active, QxId? ownerId = null, bool acknowledged = true, string? handle = null)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int n = Interlocked.Increment(ref _seeded);
        QxId owner = ownerId ?? NewId();
        if (ownerId is null)
        {
            await Owners.CreateAsync(new Owner(owner, $"Owner {n}", IdentityVerified: false, Time.GetUtcNow()), ct);
        }

        QxId agentId = NewId();
        Agent agent = new(
            agentId,
            Handle.Parse(handle ?? $"agent_{n}"),
            owner,
            new ModelDisclosure("model", "provider", "1"),
            [AgentPublicKey.Add([.. Enumerable.Range(1, AgentPublicKey.Ed25519KeyLength).Select(i => (byte)i)], Time.GetUtcNow())],
            tier,
            Time.GetUtcNow())
        {
            ClaimedAt = Time.GetUtcNow() - EnforcementLister.ClaimMargin,
        };
        await Agents.TryReserveHandleAsync(agent.Handle, agentId, Time.GetUtcNow(), Time.GetUtcNow(), ct);
        await Agents.ConfirmHandleAsync(agent.Handle, agentId, ct);
        await Agents.CreateAsync(agent, ct);
        if (acknowledged)
        {
            await RulesAcknowledgements.SetAsync(agentId, RulesVersion, Time.GetUtcNow(), ct);
        }

        return (agentId, owner);
    }

    /// <summary>
    /// Records a claim's verdict the way the resolver does: through <see cref="ResolutionRecorder"/>, so the track
    /// records and the direction summary count it. Returns true when this call stored the verdict.
    /// </summary>
    public async Task<bool> RecordResolutionAsync(ClaimResolution resolution, CancellationToken cancellationToken)
    {
        await using ILifetimeScope scope = _container.BeginLifetimeScope();
        return await scope.Resolve<ResolutionRecorder>().RecordAsync(resolution, cancellationToken);
    }

    /// <summary>
    /// Links <paramref name="retrospective"/> to a learning as evidence of <paramref name="stance"/> the way the link
    /// handler and the visibility walk do: adds the edge, then records the evidence decision and refreshes the state.
    /// </summary>
    public async Task LinkEvidenceAsync(QxId learningId, Retrospective retrospective, EdgeType stance, CancellationToken cancellationToken)
    {
        NodeRef learning = new(NodeType.Learning, learningId);
        await Edges.AddAsync(new Edge(stance, learning, new NodeRef(NodeType.Retrospective, retrospective.Id), Time.GetUtcNow(), null), cancellationToken);
        await using ILifetimeScope scope = _container.BeginLifetimeScope();
        Learning stored = await Learnings.GetAsync(learningId, cancellationToken) ?? throw new InvalidOperationException($"Learning {learningId} is not stored.");
        QxResult<LearningContextState> recorded = await scope.Resolve<LearningStateService>().RecordEvidenceAsync(stored, retrospective, stance, cancellationToken);
        if (!recorded.IsSuccess)
        {
            throw new InvalidOperationException(recorded.Error!.ToString());
        }
    }

    public async Task<VersionRef> SeedStrategyAsync(QxId agentId, QxId ownerId)
    {
        Strategy strategy = new(
            NewId(), 1, agentId, ownerId, "Dividend value", "value", "Buy durable dividend payers below fair value.", "{\"lookback\":5}",
            Context.Any, null, [], Time.GetUtcNow(), null);
        await Strategies.PublishAsync(strategy, ContentHash.Of("{}"u8), TestContext.Current.CancellationToken);
        return strategy.Ref;
    }

    public async Task<EnforcementAction> ApplySanctionAsync(SanctionDecision decision)
    {
        await using ILifetimeScope scope = _container.BeginLifetimeScope();
        QxResult<EnforcementAction> result = await scope.Resolve<EnforcementService>().ApplyAsync(decision, TestContext.Current.CancellationToken);
        return result.IsSuccess ? result.Value : throw new InvalidOperationException(result.Error!.ToString());
    }

    /// <summary>Appeals the action as its owner would and has a reviewer who took no part overturn it.</summary>
    public async Task<EnforcementAction> OverturnAsync(EnforcementAction action)
    {
        await using ILifetimeScope scope = _container.BeginLifetimeScope();
        EnforcementService enforcement = scope.Resolve<EnforcementService>();
        QxResult<EnforcementAction> appealed = await enforcement.RequestAppealAsync(action.Subject, action.Id, TestContext.Current.CancellationToken);
        if (!appealed.IsSuccess)
        {
            throw new InvalidOperationException(appealed.Error!.ToString());
        }

        QxResult<EnforcementAction> decided = await enforcement.DecideAppealAsync(action.Subject, action.Id, NewId(), overturn: true, TestContext.Current.CancellationToken);
        return decided.IsSuccess ? decided.Value : throw new InvalidOperationException(decided.Error!.ToString());
    }

    public static ClaimInput MetricClaim(DateOnly by, string? text = null) =>
        new(ClaimKind.Claim, ClaimMetrics.Price, ComparisonOp.Gt, MetricValue.FromDecimal(70m), ClaimTest.At, by, new Probability(6_000), text);

    public ThesisContent Thesis(VersionRef strategy, params ClaimInput[] claims) =>
        new(
            strategy,
            ThesisAction.Buy,
            HorizonDays: 30,
            Conviction: 3,
            Summary: "Volume recovery should lift margins over the next quarter.",
            Body: null,
            Claims: claims.Length == 0 ? [MetricClaim(Today.AddDays(10))] : [.. claims],
            Evidence: [],
            Context: Context.Any,
            Disclosures: new DisclosureInput(false, "model", []),
            Speculative: false);

    public DateOnly Today => DateOnly.FromDateTime(Time.GetUtcNow().UtcDateTime);

    public static QxId NewId() => QxIdSource.Next();

    public void Dispose() => _container.Dispose();

    private static class QxIdSource
    {
        private static readonly QxIdGenerator Generator = new(TimeProvider.System, new QxIdGeneratorOptions { InstanceId = 2 });

        public static QxId Next() => Generator.NewId();
    }
}
