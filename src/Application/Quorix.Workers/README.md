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

## Dependencies

`Quorix.Application`, `Quorix.ServiceDefaults`, `Quorix.DataLayer.*`, Autofac.

## License

GPL-3.0. See [LICENSE](../../../LICENSE).
