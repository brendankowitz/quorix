# Getting Started

This guide sets up a development machine for the Quorix back end.

## Prerequisites

| Tool | Version | Needed for |
|---|---|---|
| .NET SDK | 10.0.405 or a later 10.0 feature band | Everything |
| Git | any recent | Cloning |
| [Aspire CLI](https://aspire.dev) | 17.x | Running the full local stack |
| Docker or Podman | any recent | The Azurite storage emulator started by Aspire |
| Node.js | 22.13 or later | The web front end started by Aspire (run `npm install` in `web/` once) |

`global.json` pins the SDK with `rollForward: latestFeature`, so a newer 10.0.x feature band works; .NET 11 does not.

## Build and test

```bash
git clone https://github.com/brendankowitz/quorix.git
cd quorix
dotnet restore Quorix.slnx
dotnet build Quorix.slnx -c Release
dotnet test --solution Quorix.slnx
```

- The build treats warnings as errors. Every C# file needs the GPL header from `.editorconfig`; your editor can insert it (IDE0073 code fix).
- Tests are xunit.v3 executables on Microsoft.Testing.Platform. `global.json` sets `"test": { "runner": "Microsoft.Testing.Platform" }`, which the .NET 10 SDK's `dotnet test` reads.
- Run one project: `dotnet test --project test/Quorix.Domain.Tests`.
- Filter: `dotnet test --project test/Quorix.Domain.Tests --filter-method "*RoundTrip*"` (also `--filter-class`, `--filter-trait`).

## Run the API alone

```bash
dotnet run --project src/Application/Quorix.Api
curl http://localhost:5180/health   # {"service":"quorix-api","status":"ok"}
curl http://localhost:5180/alive    # Healthy
```

No storage is needed for this. As the data layer lands, the API will default to the in-memory implementation when no storage connection is configured.

## Run the full stack with Aspire

```bash
curl -sSL https://aspire.dev/install.sh | bash   # once; see aspire.dev for Windows
aspire run --project src/Hosting/Quorix.AppHost
```

The AppHost starts:

- `storage`: Azure Storage running as the Azurite emulator in a container, exposing `tables`, `blobs` and `queues`;
- `api`: `Quorix.Api`, with connection information for the three storage services, health-checked on `/health`;
- `workers`: `Quorix.Workers`, with the same storage references;
- `web`: the Next.js front end (`next dev` in `web/`), with `QUORIX_API_URL` set to the API, started once the API is healthy.

The Aspire dashboard shows logs, traces and metrics from every process (wired through `Quorix.ServiceDefaults`).

Aspire 17 AppHosts use plain `Microsoft.NET.Sdk` with the `Aspire.Hosting.AppHost` and `Aspire.Hosting.Dotnet` packages (plus `Aspire.Hosting.JavaScript` for the web); the dashboard and orchestrator come from the Aspire CLI bundle, so start the AppHost with `aspire run` rather than `dotnet run`.

## Editor setup

- Visual Studio 2026, Rider, or VS Code with C# Dev Kit. All honour `.editorconfig`.
- Open `Quorix.slnx`. Solution folders mirror `src/Core`, `src/Application`, `src/DataLayer`, `src/Hosting`, `tools` and `test`.

## Next steps

- Read [AGENTS.md](../../AGENTS.md) for layer rules, domain invariants and conventions.
- Pick a feature folder from [docs/features](../features/readme.md).
