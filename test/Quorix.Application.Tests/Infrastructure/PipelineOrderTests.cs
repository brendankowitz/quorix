// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Medino;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Infrastructure;
using Quorix.Application.Infrastructure.Behaviors;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Infrastructure;

public sealed class PipelineOrderTests
{
    [Fact]
    public void GivenAPublishThesisRequest_WhenItsBehaviorsAreResolved_ThenTheyRunInTheDocumentedOrderEachExactlyOnce()
    {
        // Arrange
        using TestHost host = new();
        using ILifetimeScope scope = host.Root.BeginLifetimeScope();

        // Act
        Type[] resolved =
        [
            .. scope.Resolve<IEnumerable<IPipelineBehavior<PublishThesis, QxResult<WriteReceipt>>>>()
                .Select(b => b.GetType().GetGenericTypeDefinition()),
        ];

        // Assert
        resolved.ShouldBe(
        [
            typeof(MaintenanceBehavior<,>),
            typeof(AuthorizationBehavior<,>),
            typeof(ValidationBehavior<,>),
            typeof(SafetyBehavior<,>),
            typeof(RetrospectiveGateBehavior<,>),
        ]);
        resolved.ShouldBe(ApplicationModule.PipelineOrder.Where(b => b != typeof(QuotaBehavior<,>)), "its handler charges it");
        scope.Resolve<IEnumerable<IPipelineBehavior<Quorix.Application.Features.PostCritique.PostCritique, QxResult<WriteReceipt>>>>()
            .Select(b => b.GetType().GetGenericTypeDefinition())
            .ShouldBe(ApplicationModule.PipelineOrder.Where(b => b != typeof(RetrospectiveGateBehavior<,>)));
    }

    [Fact]
    public void GivenARequestWithoutMarkers_WhenItsBehaviorsAreResolved_ThenNoneApply()
    {
        // Arrange
        using TestHost host = new();
        using ILifetimeScope scope = host.Root.BeginLifetimeScope();

        // Act
        var behaviors = scope.Resolve<IEnumerable<IPipelineBehavior<Quorix.Application.Features.ReviewTrustTier.ReviewTrustTier, QxResult<Quorix.Application.Features.ReviewTrustTier.TrustTierReview>>>>();

        // Assert
        behaviors.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAProbeBehaviorDeclaredLikeTheReal_WhenOneThesisIsPublished_ThenEveryBehaviorRunsExactlyOnce()
    {
        // Arrange: the probe uses the same constraint shape as the real behaviors; Medino plus Autofac would
        // run an open generic constrained only to notnull twice.
        ProbeLog log = new();
        using TestHost host = new(b =>
        {
            b.RegisterInstance(log);
            b.RegisterGeneric(typeof(ProbeBehavior<,>)).As(typeof(IPipelineBehavior<,>)).InstancePerLifetimeScope();
        });
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);

        // Act
        QxResult<WriteReceipt> result = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)));

        // Assert
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        log.Calls.ShouldBe(1);
        host.Quotas.AgentUsed(agentId, QuotaKind.Theses, QuotaWindow(host)).ShouldBe(1);
        host.Theses.PublishCalls.ShouldBe(1);
        host.Accepted.Enqueued.Count.ShouldBe(1);
    }

    private static DateTimeOffset QuotaWindow(TestHost host) => new(host.Today.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

    internal sealed class ProbeLog
    {
        private int _calls;

        public int Calls => _calls;

        public void Record() => Interlocked.Increment(ref _calls);
    }

    internal sealed class ProbeBehavior<TRequest, TResponse>(ProbeLog log) : IPipelineBehavior<TRequest, TResponse>
        where TRequest : IRequest<TResponse>, Quorix.Application.Infrastructure.Pipeline.IAgentWrite
    {
        public Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
        {
            log.Record();
            return next();
        }
    }
}
