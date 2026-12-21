# Plan: reported issues, December 2026

See `feature.md` for scope and acceptance criteria.

## Steps

- [x] 0. NuGet update — all packages except the held `MongoDB.Driver`; Tharga.Blazor 3.0.0 migration; build + full suite; commit `chore(deps): nuget update`
  - `96fe1d0`. Microsoft.* by framework (10.0.16 / 11.0.1), Tharga.Blazor 3.0.0, Communication 1.4.3, Mcp 2.1.3, Runtime 1.2.3, test packages; samples stay on 10.x. Driver held at 3.9.0 (#158).
  - Blazor 3.0.0: dropped the unused `@using Blazored.LocalStorage`; the sample references Blazored.LocalStorage 4.5.0 itself.
  - Radzen 13 brings the net11.0 Components analyzers: three new warnings (BL0012 x2, BL0016) fixed. `CallView.ReloadDataAsync` no longer renders itself; the public `RefreshAsync` does (the other callers are events or already render). `CallDialog` clipboard copy catches `JSException`.
  - Also clears master's NU1903 warning (Microsoft.Extensions.Validation 10.0.14, GHSA-rqwp-67g9-2w53).
  - Build 0 warnings; 933 passed / 8 skipped on each of net10.0 and net11.0.
- [x] 1. #206 — `CollectionView` handlers through `InvokeAsync` with a catch; test
  - `OnCollectionInfoChanged` / `OnCollectionDropped` are now thin `async void` shells: `InvokeAsync` into `ApplyCollectionInfoAsync` / `ApplyCollectionDroppedAsync`, catch `ObjectDisposedException`, log any other exception as a Warning (new `ILogger<CollectionView>`). Lookups use `FirstOrDefault`, so a duplicate key can no longer throw.
  - Same defect found in `CollectionDialog.OnCollectionInfoChanged` (state assigned off the dispatcher, `ToIndexModel`/`CanExecuteActions` outside the try): fixed the same way.
  - Decision: guard by source scan (`BlazorAsyncVoidHandlerTests`), not bUnit — the test project has no component-test infrastructure. Rule: only early-return guards, then one `try` that calls `InvokeAsync`, then catches. Self-checks: finds the #206 handlers, no file scanned twice, rejects the pre-fix shape, accepts the fixed one. Run against the pre-fix sources it reports exactly the three handlers.
  - 936 passed / 8 skipped per framework.
- [x] 2. #212 — per-context failure handling in `GetInstancesAsync`; remove the bad context from cache and `_monitor`; test
  - Reproduced first against the local server: `Command find failed: Invalid namespace specified: <db>_has space._clean` (from `ReadAllCleanInfoAsync`).
  - New `Internals/DatabaseNameRules`: names MongoDB refuses on every platform (`/\. "$`, NUL, empty, 64+ UTF-8 bytes) and `IsInvalidNamespace` (server code 73, confirmed against the real server by a contract test).
  - Walk: a context whose database name fails the rules is skipped before any I/O; the enumerator is now driven by hand so a code-73 answer (e.g. a Windows-only character) is caught per context. Either way `DropInvalidContextAsync` logs one Warning (database, configuration, part) and removes the entries of that configuration + database name from the cache and `_monitor`. Matched by database name, not by part, so a configured context can never take full-scan entries with it.
  - **Decision:** only that deterministic fault skips and removes. Any other failure (timeout, auth) still throws as before: deleting on a connectivity blip would wipe persisted entries, and skipping would cost one timeout per context. Pinned by a test.
  - Write side: `ShouldPersistOnAccess` (extracted, unit-tested) no longer persists a Dynamic entry with an invalid database name, which is how the entry got into `_monitor` — the access event fires before the server sees a command.
  - Full-scan loop moved to `GetCollectionsFromAllDbs` so both modes share one guarded enumerator.
  - 960 passed / 8 skipped per framework.
- [x] 3. #205 — always deliver the end of a recorded call; test
  - `MongoDbServiceFactory` remembers calls whose start passed the gate (`_recordedCalls`, only under `WhenConsumed`, the one level where `ShouldRecord` can flip, so Full/OnDemand pay nothing). Their end is always delivered; the final end removes the entry. Intermediate (`final: false`) ends of a recorded call are delivered too. Step timeline still dropped when steps are not consumed.
  - Unrecorded calls ending while idle are still dropped (no per-call cost for an idle process).
  - `WhenConsumedRecordingTests` (4): three failed before the fix (leak reproduced), one pins the idle drop. 964 passed / 8 skipped per framework.
- [x] 4. #211 — URL and configuration caches per service provider; test
  - New `Internals/RepositoryConfigurationCache` (both dictionaries), registered as a singleton by `AddMongoDB`, passed through `RepositoryConfigurationLoader` into each `RepositoryConfigurationInternal`. Keys unchanged; the static fields are gone.
  - Reproduced first: the second provider resolved database `A`. `RepositoryConfigurationCacheTests` (2): two providers with one configuration name resolve their own URLs; one provider still reads the connection string once for repeat lookups.
  - `ConfigurationTests` passed a different environment per theory case only to dodge the static cache; it now passes its own cache.
  - 966 passed / 8 skipped per framework.
- [x] 5. Full suite on net10.0 and net11.0 — run before every commit; last: 966 passed / 8 skipped on each, 0 warnings.
- [x] 6. Docs check (README, `docs/`)
  - #212 changes documented behaviour: one paragraph under README *Monitor* and `docs/articles/monitoring.md` (invalid names never persisted; stored ones skipped with a warning and removed; "before 2.22.1" — CI computes 2.22.<next patch> from `MAJOR_MINOR: '2.22'`).
  - #205, #206, #211: fixes to behaviour the docs already describe correctly; nothing documented the static cache or its workaround. Blazor 3.0: no doc mentions `ILocalStorageService`. Nothing else to change.
- [~] 7. Push branch, ask the user to test
  - Open question for the user: Tharga.MongoDB.Blazor now pulls Tharga.Blazor 3.0.0, which stops registering `ILocalStorageService`. A host that injected it only through `AddThargaBlazor` must add Blazored.LocalStorage itself. Shared rule: suggest a minor bump when compatibility breaks → 2.23 (`MAJOR_MINOR` in build.yml, and the "before 2.22.1" docs line).

## Notes

## Last session

2026-12-21: steps 0–6 done in six commits on `fix/reported-issues-2026-12` (package update, #206, #212, #205, #211, docs). Not pushed. Next: the user decides 2.22.1 vs 2.23.0 (see step 7), then push, the user tests from the branch, then close-out: re-run `dotnet outdated`, archive `feature.md` to the Plan directory `done/reported-issues-2026-12.md`, `git rm -r plan`, `fix: reported issues 2026-12 complete`, open the PR with `Closes #205 #206 #211 #212`, and comment on each issue (public repo: confirm the text first). #178's `ILocalStorageService` half is done by the Tharga.Blazor 3.0 bump; its chart-axis half is still open.
