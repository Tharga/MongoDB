# Feature: GetInfoAsync can be cancelled and no longer blocks (GitHub #195)

Branch: `fix/getinfo-cancellation`. Ships as **2.23** (binary-breaking signature).

## Goal

`IMongoDbService.GetInfoAsync` counts collections with the synchronous `ListCollections`, so it holds its thread for
the whole server round trip and returns its `Task` only after it. It takes no `CancellationToken`. A health check
cannot bound it: `WaitAsync(token)` with a 10 s deadline waited 25.7 s during a connection stall. The library's own
`MongoDbHealthCheck` has the same gap, because `MongoDbConnectivityState.ProbeAsync` passes no token.

## Decision

Add a trailing `CancellationToken cancellationToken = default` to `GetInfoAsync`, in place, the same way #166 added
tokens to the writes (user decision 2026-10-25): one method, no overload. Binary break for a caller built against
2.22, hence 2.23. No Toolkit package calls `GetInfoAsync` (checked 2026-12-21; Team's tests substitute
`IMongoDbService` but never call it), so no rebuild cascade. A Moq setup on `GetInfoAsync` must add
`It.IsAny<CancellationToken>()` after the upgrade (C# expression trees cannot omit optional arguments).

## Scope

- `IMongoDbService.GetInfoAsync(bool assureFirewall = true, CancellationToken cancellationToken = default)`.
- `MongoDbService.GetInfoAsync`: count with `ListCollectionNamesAsync` + `ToListAsync`, both with the token. No
  synchronous server call before the first `await`.
- Cancellation stays non-throwing: a cancelled call returns `CanConnect = false` with a message saying it was
  cancelled before the server answered.
- Firewall step: `IMongoDbFirewallStateService` and the Atlas / Quilt4Net clients take no token. Bound the *wait*
  with `WaitAsync(cancellationToken)`; the firewall call itself runs on and caches its result for the next caller.
  Threading a token through the public firewall interfaces is out of scope.
- `MongoDbConnectivityState`: `CheckWithRetryAsync` passes its token to `ProbeAsync`, which passes it to
  `GetInfoAsync`, so `MongoDbHealthCheck` (live) is bounded by the health-check token.
- `AddMongoDb(..., TimeSpan? timeout = null)`: added during the work. ASP.NET Core cancels a check's token at its
  registration timeout; the helper had no way to set one, so through it the token rarely fired. Trailing optional
  parameter, same style as the token.
- Not added: a `GetCollectionsAsync(CancellationToken)` (the issue's optional item 4). Nothing in the library needs
  it; `GetInfoAsync` was the only caller of `GetCollections()`.

## Acceptance criteria
- Against a closed port, `GetInfoAsync(false, token)` returns its `Task` at once (fails today: blocks until server
  selection times out), and with the token cancelled it completes promptly with `CanConnect = false` and a
  cancellation message, without throwing.
- The token given to `IMongoDbConnectivityState.CheckAsync` reaches `GetInfoAsync`.
- These tests need no server, so they run in CI (not in a class with database setup or cleanup).
- Full suite passes on net10.0 and net11.0; the CI set (`--filter-not-trait "Category=Database"`) passes too.
- `MAJOR_MINOR` 2.23; README *Health / readiness endpoint* (and `docs/` if it covers it) describes the token, the
  non-throwing cancellation and the upgrade note.
- #195 closed through the PR.

## Done condition
All acceptance criteria met, user has tested from the pushed branch and said it is done.
