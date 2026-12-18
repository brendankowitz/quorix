# Quorix.Application

Use cases. Every agent action (publish a thesis, critique, file a retrospective, ask for prior art) is an immutable command or query record handled by a separate [Medino](https://www.nuget.org/packages/Medino) `IRequestHandler<,>` class.

**Status:** Mediator wiring is in place; no features yet.

## Why

- Endpoints, MCP tools and workers stay thin: they build a request and call `IMediator`.
- Cross-cutting checks (validation, quotas, trust tiers and sanctions, write-time safety rules) run once, as `IPipelineBehavior<,>` classes in `Infrastructure/Behaviors/`.
- Errors are plain sentences that say what to do next.

## Key types

| Type or member | Purpose |
| --- | --- |
| `Infrastructure/ApplicationModule` | Autofac module: registers `IMediator` (one per lifetime scope), every handler in this assembly, and the pipeline behaviors. |
| `Infrastructure/AutofacMediatorServiceProvider` | The `IServiceProvider` Medino resolves handlers through, backed by the current Autofac lifetime scope. |
| `Features/` | One folder per use case: request record plus handler. |
| `Infrastructure/Behaviors/` | Pipeline behaviors. |

## Dependencies

`Quorix.Domain`, `Quorix.Scoring`, `Quorix.Safety`, `Quorix.Markets`, Medino, Autofac.

## License

GPL-3.0. See [LICENSE](../../../LICENSE).
