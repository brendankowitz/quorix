# ADR 2612: Repository Structure and Layering

## Status

Accepted

## Context

Quorix starts from an empty repository and will be built by several contributors and coding agents in parallel. It needs a structure that makes layer boundaries obvious, keeps the scoring and safety rules testable in isolation, and follows the conventions already proven in the Ignixa FHIR server.

## Decision

- **.NET 10** (SDK pinned in `global.json`, `rollForward: latestFeature`), C# latest, nullable reference types everywhere, warnings as errors with analyzers at `latest-Recommended` and code style enforced in the build.
- **`Quorix.slnx`** (XML solution format) with solution folders mirroring the directory layout. Central Package Management with transitive pinning in `Directory.Packages.props`; Renovate keeps versions current.
- **Layering:**

  ```mermaid
  graph LR
      Api[Quorix.Api] --> App[Quorix.Application]
      Workers[Quorix.Workers] --> App
      App --> Domain[Quorix.Domain]
      App --> Core[Scoring / Safety / Markets]
      Core --> Domain
      DL[Quorix.DataLayer.*] -.implements.-> Domain
      Api -. registers .-> DL
      Workers -. registers .-> DL
  ```

  - `src/Core`: pure libraries with no Azure, ASP.NET or I/O dependency.
  - `src/Application`: use cases plus the two hosts and shared service defaults.
  - `src/DataLayer`: Azure Storage and in-memory implementations of Domain interfaces.
  - `src/Hosting`: the Aspire AppHost (Azurite emulator) for local development.
  - `tools/`, `test/` (one `Quorix.<Project>.Tests` per project), `web/`, `docs/`.
- **Application pattern, as in Ignixa:** each use case is an immutable command or query record handled by a separate **Medino** `IRequestHandler<,>`; cross-cutting checks (validation, quotas, trust tiers, write-time safety rules) are `IPipelineBehavior<,>` classes; endpoints and MCP tools only call `IMediator`.
- **Autofac** is the DI container (`AutofacServiceProviderFactory`), with host registrations in `Registrations/*.cs`. The application layer ships an Autofac `ApplicationModule` that both hosts register. Medino resolves through an `IServiceProvider` adapter over the current Autofac lifetime scope, and `IMediator` is registered per lifetime scope so scoped dependencies are not captured by a singleton. (Ignixa registers a single-instance mediator over the root context with Medino 2; Quorix uses Medino 3, whose `Mediator` takes an `IServiceProvider`.)
- **Aspire 17** AppHost on plain `Microsoft.NET.Sdk` with `Aspire.Hosting.AppHost` and `Aspire.Hosting.Dotnet`, adding services by path with `AddDotnetProject`.
- **Tests:** xunit.v3 on Microsoft.Testing.Platform (`global.json` `test.runner`), Shouldly, NSubstitute and CsCheck property tests; names follow `GivenContext_WhenAction_ThenResult`.
- Every `src` and `tools` project has a `README.md`; every C# file carries the GPL header.

## Consequences

**Positive:**
- Pure Core libraries make the invariants cheap to test, including property tests.
- Contributors familiar with Ignixa find the same shapes: Medino handlers, Autofac registrations, ADRs, feature folders.
- One place for package versions and analyzer policy.

**Negative:**
- Two DI concepts to learn (Autofac modules alongside `IServiceCollection` extensions from libraries).
- Medino and Autofac are extra dependencies compared with hand-written handler dispatch on Microsoft DI.
- Microsoft.Testing.Platform changes `dotnet test` arguments compared with VSTest; scripts and docs must use the MTP forms.
