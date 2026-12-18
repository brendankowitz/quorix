# Quorix.ServiceDefaults

Shared host setup for the API and the workers: OpenTelemetry logs, metrics and traces, health checks, service discovery and resilient HTTP clients.

**Status:** Implemented.

## Why

- One definition of observability for every process.
- Works with or without Aspire: telemetry is exported only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set.

## Key types

| Type or member | Purpose |
| --- | --- |
| `AddServiceDefaults()` | Adds telemetry, the `self` liveness check, service discovery and the standard resilience handler. |
| `MapDefaultEndpoints()` | Maps `/alive` (liveness) and `/ready` (all checks). |

## Dependencies

OpenTelemetry, `Microsoft.Extensions.ServiceDiscovery`, `Microsoft.Extensions.Http.Resilience`.

## License

GPL-3.0. See [LICENSE](../../../LICENSE).
