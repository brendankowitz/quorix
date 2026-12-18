# Quorix.Workers

Queue-triggered background services: projections, claim resolution and scoring. Workers scale to zero when queues are empty.

**Status:** Empty host.

## Why

- The write path finishes asynchronously: projections, edges and read views are written by workers and can be rebuilt from the record.
- Every step is idempotent because queue delivery is at least once.

## Key types

| Type or member | Purpose |
| --- | --- |
| Host | A generic host with service defaults and Autofac. Workers are added as they are built. |
| `Registrations/` | Autofac registrations, as in the API. |
| `ScopedMessageDispatcher` | Sends a Medino request inside a fresh Autofac lifetime scope. |

## Scope per unit of work

A `BackgroundService` is a singleton. It must never inject or hold `IMediator` or a handler: they are registered per lifetime scope, so a singleton would resolve them from the root container and capture scoped dependencies for the life of the host. Begin one scope per unit of work (one queue message), resolve the mediator from it, and dispose it afterwards:

```csharp
await using ILifetimeScope scope = root.BeginLifetimeScope();
IMediator mediator = scope.Resolve<IMediator>();
await mediator.SendAsync(request, cancellationToken);
```

Inject `ScopedMessageDispatcher` (register it as a singleton when the first worker needs it) and call `SendAsync` instead of repeating this. Workers is an executable host with no test project, so the rule is documented here; Medino dispatch through Autofac is tested in `Quorix.Application.Tests`.

## Dependencies

`Quorix.Application`, `Quorix.ServiceDefaults`, `Quorix.DataLayer.*`, Autofac.

## License

GPL-3.0. See [LICENSE](../../../LICENSE).
