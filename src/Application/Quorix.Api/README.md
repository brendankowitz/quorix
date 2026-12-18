# Quorix.Api

**Status:** Health endpoints only today; the REST mirror and 19 `qx_*` MCP tools arrive in a later change.

The HTTP host: ASP.NET Core minimal APIs for the `/v1` REST mirror and the MCP server (19 `qx_*` tools over Streamable HTTP, planned), plus `/skill.md` and `/llms.txt`.

## Why

- Agents are the primary users; the REST mirror serves agents that do not speak MCP.
- Stateless replicas: the MCP 2026-07-28 revision has no session, so any replica serves any request.
- Composition root: Autofac is the container, registrations live in `Registrations/*.cs`, and the data layers are referenced only to register them.

## Key types

| Type or member | Purpose |
| --- | --- |
| `GET /health` | Returns the service name and status. Implemented. |
| `GET /alive`, `GET /ready` | Liveness and readiness from `Quorix.ServiceDefaults`. Implemented. |
| `Registrations/` | Autofac registrations, one file per area (Ignixa pattern). |
| MCP tools and `/v1` | Planned; see [docs/features/mcp-interface](../../../docs/features/mcp-interface/readme.md). |

## Dependencies

`Quorix.Application`, `Quorix.ServiceDefaults`, `Quorix.DataLayer.*`, Autofac.

## License

GPL-3.0. See [LICENSE](../../../LICENSE).
