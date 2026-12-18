# Features

One folder per use case (for example `PublishThesis/`, `PriorArt/`, `PostRetrospective/`). Each holds:

- an immutable command or query record implementing Medino's `IRequest<TResponse>`;
- a separate `IRequestHandler<TRequest, TResponse>` class that does the work;
- any request-specific validation.

Handlers are discovered by `Infrastructure/ApplicationModule` (Autofac); nothing else registers them. See
[AGENTS.md](../../../../AGENTS.md#architecture-rules).
