# Plan: GetInfoAsync cancellation (#195)

See `feature.md` for scope and acceptance criteria.

## Steps

- [x] 0. NuGet check: nothing new (only the per-framework Microsoft.* split and the #158 driver hold). No commit.
- [x] 1. Failing test: `GetInfoAsync` against a closed port returns its `Task` before the server round trip
  - `GetInfoAsyncCancellationTests` (no server: a port bound by the OS and released). Red before the fix: the Task came back after 2.04 s, the server selection timeout.
- [x] 2. Token on `GetInfoAsync`; async collection count; non-throwing cancellation; firewall wait bounded
  - `ListCollectionNamesAsync` + `ToListAsync` with the token. A cancellation returns `CanConnect = false`, "Cancelled before <server>/<db> answered." Firewall wait bounded with `WaitAsync`. The driver honours the token during server selection (cancelled at 200 ms, back well under 5 s with a 30 s selection timeout).
  - Our four Moq setups on `GetInfoAsync` stopped compiling (CS0854, an expression tree cannot omit the new optional argument): they now add `It.IsAny<CancellationToken>()`. Consumers mocking it hit the same: upgrade note.
- [x] 3. Token through `MongoDbConnectivityState` (`CheckWithRetryAsync` → `ProbeAsync` → `GetInfoAsync`); test
  - `StartupConnectivityTests.CheckAsync_PassesItsTokenToGetInfoAsync`: red before (the probe called without the token), green after. `MongoDbHealthCheck` already passed its token to `CheckAsync`, so the live check is now bounded end to end.
- [x] 4. `MAJOR_MINOR` 2.23 (no 2.23.* tag yet, so CI computes 2.23.0)
- [x] 5. Full suite on net10.0 and net11.0, plus the CI set without a server
  - Full: 970 passed / 8 skipped per framework. CI set (`--filter-not-trait "Category=Database"`, Release): 588 per framework. Build 0 warnings.
  - After step 6: 971 passed / 8 skipped per framework; CI set 589 per framework.
- [x] 6. Docs check (README, `docs/`)
  - Found while documenting: `AddMongoDb` could not set a registration timeout, and ASP.NET Core cancels a check at that timeout, so through the helper the new token rarely fired. Added `TimeSpan? timeout = null` (trailing, like the token); `StartupConnectivityTests.HealthCheckRegistration_CarriesTheTimeout_...`.
  - README *Health / readiness endpoint*: sample shows `timeout`, one paragraph on cancellation (non-throwing, firewall wait only), and an "Upgrading to 2.23" note (rebuild; Moq setups add `It.IsAny<CancellationToken>()`). `docs/` has no connectivity/health article (only a `AddMongoDbUniqueIndexes` mention in getting-started), so nothing there.
- [~] 7. Push branch, ask the user to test

## Notes

## Last session

2026-12-21: steps 0-6 done in four commits on `fix/getinfo-cancellation` (fix, bump to 2.23, `AddMongoDb` timeout, docs). Not pushed: waiting for the user's approval to push, then the user tests from the branch. Then close-out: re-run `dotnet outdated`, archive `feature.md` to the Plan directory `done/getinfo-cancellation.md`, `git rm -r plan`, `fix: getinfo cancellation complete`, open the PR with `Closes #195`.
