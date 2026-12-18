# Quorix.AppHost

The Aspire AppHost for local development: one Azure Storage account (the Azurite emulator in a container) with tables, blobs and queues, wired to the API and the workers.

**Status:** Builds; not yet exercised end to end.

## Why

- F5 with the real storage model: the same Table, Blob and Queue APIs as production, without an Azure subscription.
- Aspire 17 style: plain `Microsoft.NET.Sdk` with `Aspire.Hosting.AppHost` and `Aspire.Hosting.Dotnet`; services are added by path with `AddDotnetProject` (the old `Aspire.AppHost.Sdk` is obsolete, ASPIRE012).

## Key types

| Type or member | Purpose |
| --- | --- |
| `AppHost.cs` | Declares `storage` (emulator), `tables`, `blobs`, `queues`, `api` and `workers`. |

## Dependencies

Aspire 17 hosting packages. Running it needs the [Aspire CLI](https://aspire.dev) (`aspire run`, which supplies the dashboard and orchestrator) and a container runtime for Azurite.

## License

GPL-3.0. See [LICENSE](../../../LICENSE).
