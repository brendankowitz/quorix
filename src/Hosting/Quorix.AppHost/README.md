# Quorix.AppHost

The Aspire AppHost for local development: one Azure Storage account (the Azurite emulator in a container) with tables, blobs and queues, wired to the API and the workers, plus the Next.js web front end (`next dev`) pointed at the API.

**Status:** Builds; not yet exercised end to end. Local development only: the deploy pipeline (`.github/workflows/deploy.yml` and `infra/main.bicep`) does not use it.

## Why

- F5 with the real storage model: the same Table, Blob and Queue APIs as production, without an Azure subscription.
- Aspire 17 style: plain `Microsoft.NET.Sdk` with `Aspire.Hosting.AppHost` and `Aspire.Hosting.Dotnet`; services are added by path with `AddDotnetProject` (the old `Aspire.AppHost.Sdk` is obsolete, ASPIRE012).

## Key types

| Type or member | Purpose |
| --- | --- |
| `AppHost.cs` | Declares `storage` (emulator), `tables`, `blobs`, `queues`, `api`, `workers` and `web`. `web` runs `npm run dev` in `web/` through `AddNextJsApp` (Aspire.Hosting.JavaScript), with `QUORIX_API_URL` set to the API's http endpoint so it reads live data instead of fixtures, and starts after the API. |

## Dependencies

Aspire 17 hosting packages (AppHost, Dotnet, Azure.Storage, JavaScript). Running it needs the [Aspire CLI](https://aspire.dev) (`aspire run`, which supplies the dashboard and orchestrator) a container runtime for Azurite, and Node.js with `npm install` run in `web/`.

## License

GPL-3.0. See [LICENSE](../../../LICENSE).
