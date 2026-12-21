# Feature: reported issues, December 2026

Branch: `fix/reported-issues-2026-12` (one PR for all parts).

## Goal

Fix four reported bugs, all confirmed present on `master` (2.22.0) on 2026-12-21. None changes public API, so
the release can be a patch.

## Scope

### 0. NuGet update (first commit)
- Every available update except `MongoDB.Driver`, held at 3.9.0 by #158.
- Tharga.Blazor 2.5.1 -> 3.0.0 (major). 2.7.0 moved to Radzen 13 (drops .NET 8 only); 3.0.0 removed
  Blazored.LocalStorage. Remove the unused `@using Blazored.LocalStorage` from `Tharga.MongoDB.Blazor/_Imports.razor`
  and give the Blazor sample its own `Blazored.LocalStorage` reference (it injects `ILocalStorageService`).
- `net10.0` keeps Microsoft.* 10.x, `net11.0` takes 11.x (per-framework version properties). Samples stay on 10.x.

### 1. Monitor CollectionView handlers can crash the host (GitHub #206)
- `OnCollectionInfoChanged` and `OnCollectionDropped` in `CollectionView.razor` are `async void`, not marshalled
  through `InvokeAsync`, and catch nothing. Two concurrent events for a new key append it twice; every later event
  for that key throws from `SingleOrDefault` and the unhandled exception terminates a Blazor Server host.
- Run both bodies through `InvokeAsync` with a catch, like `OnCallChanged` / `OnMonitorClientsChanged`.

### 2. One bad persisted `_monitor` entry stops `GetInstancesAsync` (GitHub #212)
- `DatabaseMonitor.GetInstancesAsync` walks every context with no per-context error handling, so one persisted
  context with an invalid database name (e.g. a `DatabasePart` with a space) ends the whole enumeration and every
  lookup through it (`FindCollectionAsync`, MCP tools).
- Per-context failure: log a warning naming configuration and database part, drop the context's entries from the
  cache and from `_monitor`, continue with the next context.

### 3. WhenConsumed: calls in flight when consumption stops leak (GitHub #205)
- `MongoDbServiceFactory` gates call start and call end separately on `ShouldRecord`. A call recorded at start whose
  end arrives after consumption stopped is never removed from `CallLibrary._inFlightCalls`.
- Always deliver the end of a call whose start was recorded.

### 4. Static database URL cache shared across service providers (GitHub #211)
- `RepositoryConfigurationInternal._databaseUrlCache` and `_configurationCache` are static and keyed without the
  connection string, so two service providers in one process with the same configuration name share URLs.
- Make the caches belong to the service provider.

## Acceptance criteria
- Build and the full test suite pass on net10.0 and net11.0, `MongoDB.Driver` still 3.9.0.
- #206: a source-scanning guard test fails on any `async void` handler in Tharga.MongoDB.Blazor that does work
  before its `try`, does not marshal through `InvokeAsync`, or has no `catch` — and is shown to fail on the pre-fix
  sources. (The test project has no bUnit; a behavioural component test would need new infrastructure, and the
  shared instructions pin markup rules with source scans.)
- #212: a test shows a context that throws is skipped with a warning, the remaining contexts are still enumerated,
  and the bad context is removed from cache and storage.
- #205: a test shows a call started while consumed and ended after consumption stopped leaves the in-flight list.
- #211: a test shows two service providers with the same configuration name and different connection strings
  resolve their own URLs.
- README / `docs/` checked; #205, #206, #211, #212 commented and closed through the PR.

## Done condition
All acceptance criteria met, user has tested from the pushed branch and said it is done.
