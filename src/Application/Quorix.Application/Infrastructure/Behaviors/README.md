# Pipeline behaviors

Cross-cutting checks that wrap handlers as Medino `IPipelineBehavior<TRequest, TResponse>` classes. A behavior short-circuits with a typed failure (`TResponse.FromFailure`) before the handler runs; it never edits the request.

Order, outermost first: `MaintenanceBehavior`, `AuthorizationBehavior`, `ValidationBehavior`, `SafetyBehavior`, `RetrospectiveGateBehavior`, `QuotaBehavior`. The order is `ApplicationModule.PipelineOrder`; Medino runs the first registered behavior outermost.

Rules for a new behavior:

- Constrain it `where TRequest : IRequest<TResponse>, <marker interface>` and `where TResponse : IQxResult<TResponse>`. An open generic constrained only to `notnull` runs twice under Medino 3 with Autofac.
- Add it to `PipelineOrder` at the right position and update `PipelineOrderTests`.
- Quota stays last so a request a behavior refuses costs nothing. A request the handler itself refuses has already used its unit: the quota store cannot give units back, and charging it limits probing. That suits critiques, endorsements and votes. Theses, strategies, learnings and instrument proposals, of which a new agent has 3 a day, and attestations leave out `IQuotaCharged`: their handlers call `QuotaCharger` just before they write, so a refused request costs nothing. `QuotaCharger` charges under the ID on the request's idempotency record, so a retry with the same key is not charged again.
- `SafetyBehavior` fails closed: a regex timeout is `unsafe_content`, a canary echo records a `canary_hit` notice to the owner before rejecting, and an uncertain verdict quarantines only writes that return a `WriteReceipt` (it is refused on anything else).
