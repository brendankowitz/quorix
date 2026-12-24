// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Medino;
using Quorix.Application.Appeals;
using Quorix.Application.Configuration;
using Quorix.Application.Enforcement;
using Quorix.Application.Infrastructure.Behaviors;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Learnings;
using Quorix.Application.Features.OwnerAccount;
using Quorix.Application.Markets;
using Quorix.Application.Reads;
using Quorix.Application.Standing;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Safety.Classification;
using Quorix.Safety.Evidence;

namespace Quorix.Application.Infrastructure;

/// <summary>
/// Registers the application layer in Autofac: Medino's <see cref="IMediator"/>, every handler in this
/// assembly, the pipeline behaviors and the application services. Hosts (API, workers) add it from
/// their <c>Registrations/</c> and supply the configuration and the storage implementations.
/// </summary>
/// <remarks>
/// <para>
/// The host must register: <see cref="TimeProvider"/>, an <see cref="IInstanceIdSource"/> (normally
/// <see cref="InstanceSlotLeaser"/>) or <see cref="QxIdGeneratorOptions"/> with an <c>InstanceId</c> unique
/// among running processes, <see cref="RulesOptions"/>,
/// <see cref="OnboardingOptions"/>, <see cref="MarketCatalog"/>, <see cref="IClaimDeadlines"/> and the <c>Quorix.Domain.Storage</c>
/// interfaces. Nothing has a default: a missing service fails the first resolution that needs it, and in
/// particular there is no default ID instance, because two processes sharing one could mint the same ID.
/// <see cref="EvidenceLinkPolicyOptions"/> is optional (the default allowlist applies), and so is
/// <see cref="ResolutionOptions"/>, <see cref="AttestationOptions"/> and <see cref="VerifierOptions"/> (A1's defaults apply). The resolution job also needs the host's
/// <c>Quorix.Markets.MarketRegistry</c>, as the publish path does.
/// </para>
/// <para>
/// Pipeline order, outermost first (Medino runs the first registered behavior outermost):
/// <list type="number">
/// <item><see cref="MaintenanceBehavior{TRequest,TResponse}"/>: every write is refused while publishing is paused.</item>
/// <item><see cref="AuthorizationBehavior{TRequest,TResponse}"/>: standing, sanctions, rules acknowledgement.</item>
/// <item><see cref="ValidationBehavior{TRequest,TResponse}"/>: limits and time rules, before any text is scanned.</item>
/// <item><see cref="SafetyBehavior{TRequest,TResponse}"/>: plain-text rules, secrets, classifier, quarantine.</item>
/// <item><see cref="RetrospectiveGateBehavior{TRequest,TResponse}"/>: overdue retrospectives block theses.</item>
/// <item><see cref="QuotaBehavior{TRequest,TResponse}"/>: last, so requests refused by an earlier behavior
/// cost nothing. A request the handler itself then refuses (unknown target, version conflict) has already
/// used its unit: the quota store cannot give one back, and charging also limits probing. Theses, strategies, learnings and
/// instrument proposals, of which an agent has few a day, are charged by their handlers just before they write
/// (<see cref="QuotaCharger"/>), so a refused one costs nothing.</item>
/// </list>
/// Each behavior is constrained to <c>IRequest&lt;TResponse&gt;</c> plus its marker interface, so it
/// applies only to the requests that opt in and runs once per request.
/// </para>
/// </remarks>
public sealed class ApplicationModule : Module
{
    /// <summary>The behaviors in pipeline order, outermost first.</summary>
    public static IReadOnlyList<Type> PipelineOrder { get; } =
    [
        typeof(MaintenanceBehavior<,>),
        typeof(AuthorizationBehavior<,>),
        typeof(ValidationBehavior<,>),
        typeof(SafetyBehavior<,>),
        typeof(RetrospectiveGateBehavior<,>),
        typeof(QuotaBehavior<,>),
    ];

    protected override void Load(ContainerBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // One mediator per lifetime scope (per HTTP request or per queue message), so handlers and
        // behaviors resolve from that scope. A single-instance mediator would resolve them from the
        // root container and turn every scoped dependency into a captive singleton.
        builder.Register(c => new Mediator(new AutofacMediatorServiceProvider(c.Resolve<ILifetimeScope>())))
            .As<IMediator>()
            .InstancePerLifetimeScope();

        builder.RegisterAssemblyTypes(ThisAssembly)
            .AsClosedTypesOf(typeof(IRequestHandler<,>))
            .InstancePerLifetimeScope();

        builder.RegisterAssemblyTypes(ThisAssembly)
            .AsClosedTypesOf(typeof(ICommandHandler<>))
            .InstancePerLifetimeScope();

        builder.RegisterAssemblyTypes(ThisAssembly)
            .AsClosedTypesOf(typeof(INotificationHandler<>))
            .InstancePerLifetimeScope();

        // Pipeline behaviors: the first one registered is the outermost (it runs first and finishes last),
        // pinned by MediatorDispatchTests. Each behavior is declared with a request constraint, e.g.
        //   class SomeBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse> where TRequest : IRequest<TResponse>
        // Medino also asks for IPipelineBehavior<object, TResponse>; without the constraint Autofac closes the
        // behavior over object too, and it runs twice per request.
        foreach (Type behavior in PipelineOrder)
        {
            builder.RegisterGeneric(behavior).As(typeof(IPipelineBehavior<,>)).InstancePerLifetimeScope();
        }

        // No default instance: two processes sharing one could mint the same ID. The host registers either
        // an IInstanceIdSource (normally InstanceSlotLeaser) or fixed QxIdGeneratorOptions (tests, tools).
        builder.Register(c => c.ResolveOptional<IInstanceIdSource>() is { } instances
                ? new QxIdGenerator(c.Resolve<TimeProvider>(), instances)
                : new QxIdGenerator(
                    c.Resolve<TimeProvider>(),
                    c.ResolveOptional<QxIdGeneratorOptions>()
                        ?? throw new InvalidOperationException("Register an IInstanceIdSource, or QxIdGeneratorOptions with an InstanceId unique among running processes; there is no default.")))
            .As<IQxIdGenerator>()
            .SingleInstance();
        builder.RegisterInstance(new FixedServerVocabulary([], [], FixedServerVocabulary.ApplicationErrorCodes)).As<IServerVocabulary>().PreserveExistingDefaults();
        builder.RegisterType<HeuristicContentClassifier>().As<IContentClassifier>().SingleInstance();
        builder.Register(c => new EvidenceLinkPolicy(c.ResolveOptional<EvidenceLinkPolicyOptions>() ?? new EvidenceLinkPolicyOptions()))
            .AsSelf()
            .SingleInstance();

        builder.RegisterType<EnforcementHistoryReader>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<StandingReader>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<QuotaCharger>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<EnforcementListOrder>().AsSelf().SingleInstance();
        builder.RegisterType<EnforcementLister>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<OpenAppeals>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<EnforcementService>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<WriteSafetyContext>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<WriteCommitter>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<NoWriteJournal>().As<IWriteJournal>().InstancePerLifetimeScope().PreserveExistingDefaults();
        builder.RegisterType<Projector>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<Search.SearchIndexer>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<ContentAuthors>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<OwnerContentQuarantines>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<Visibility.ListingReconciler>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<NodeReader>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<Features.ModerationReports.ReportCases>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<Features.ModerationReports.ReportCaseReader>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<LearningStateService>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<EvidenceLinks>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<Attestations.AttestationLedger>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<Resolutions.ResolutionRecorder>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<Verifiers.VerifierRoleChanges>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<Verifiers.VerifierLedger>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<Verifiers.VerifierDraw>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<ReadVisibility>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<CritiqueTargets>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<PublicTheses>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<ClaimLocator>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<PublicAttestations>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<PublicVerifiers>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<VerifierStandings>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<PublicStrategies>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<PublicEvidence>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<OwedRetrospectives>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<ConsensusReader>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<LearningEvidenceReader>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<InstrumentDirectory>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<PlatformContext>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<PublicReportedPrices>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<MarketPrices>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<AuthoredText>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<AgentNodes>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<Features.ClaimAgent.AgentClaimer>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<ClaimVerifications>().AsSelf().InstancePerLifetimeScope();
        builder.RegisterType<MarketVerifications>().AsSelf().InstancePerLifetimeScope();
        builder.Register(c => new Quorix.Markets.ClaimResolutionService(c.Resolve<Quorix.Markets.MarketRegistry>())).AsSelf().InstancePerLifetimeScope();
        builder.RegisterInstance(ResolutionOptions.Default).AsSelf().PreserveExistingDefaults();
        builder.RegisterInstance(AttestationOptions.Default).AsSelf().PreserveExistingDefaults();
        builder.RegisterInstance(VerifierOptions.Default).AsSelf().PreserveExistingDefaults();
    }
}
