# Feature: run the startup steps when connection strings arrive late (GitHub #181)

Branch: `feature/ready-callback-startup`. No new API; a behaviour change for hosts that set `ReadyCallback`. Rides in
2.24.0 if that has not shipped when this merges.

## Goal

With `DatabaseOptions.ReadyCallback` set (connection strings arrive later), `UseMongoDB` skips the firewall open, the
connectivity pre-check and the startup index assure, and nothing runs them once the strings arrive. Found while
planning, not in the issue: `ReadyCallback` itself is only invoked by `DatabaseMonitor.Start`, so with the monitor
disabled the application's callback is never called at all.

## Decision

- **One startup routine, two triggers.** The firewall open, connectivity check, monitor cache load and startup index
  assure move into one routine, in today's order (firewall first, since the cache load reads `_monitor`). With static
  connection strings `UseMongoDB` runs it at once, as today. With `ReadyCallback`, `UseMongoDB` invokes the callback
  itself, once, whether or not the monitor is enabled, and the `onReady` it hands over runs the routine.
- **`DatabaseMonitor.Start` no longer invokes `ReadyCallback`.** Its cache load becomes a step of the routine;
  otherwise the application's callback would run twice and subscribe twice.
- **At most once.** The routine runs on the first `onReady`. Later calls return the first run's task, so a caller
  that awaits it waits for completion and nothing runs twice.
- **Configuration names are read when ready**, since they are not known before (`GetDatabaseConfigurationNames`),
  unless the application set `UseMongoOptions.DatabaseUsage.FirewallConfigurationNames` itself.
- **`UseMongoOptions` honoured in both paths.** `OpenFirewall` defaults to true in both (today it is forced false
  when late). `AssureIndex` and `AssureIndexAtStartup` as today. `WaitToComplete`: the `onReady` task completes after
  the firewall, connectivity check and cache load, and after the index assure too when `WaitToComplete` is set.
- **A failed connectivity check when late does not throw.** The host has already started, so `FailFast` cannot stop
  it: log Critical, call `StartupFailureCallback`, run degraded (the connectivity state and health check report
  unhealthy). The `onReady` task does not fault.

## Scope

- `MongoDbRegistrationExtensions.UseMongoDB`, `DatabaseMonitor.Start`, XML docs of `ReadyCallback` and
  `UseMongoOptions`, README ("Resilient startup connectivity" says the pre-check is skipped when late).

## Acceptance criteria

Tests on a real host (`AddMongoDB` + `UseMongoDB`) against the local MongoDB, with a stand-in firewall service and a
`127.0.0.1` URL so the firewall step is not skipped as localhost:

- With `ReadyCallback` and the monitor disabled, the callback is invoked (red today: never).
- Before `onReady`: no firewall call, no connectivity check, no index assure. After it: the firewall is opened per
  configuration, the connectivity state is checked, a registered collection's unique index exists
  (`AssureIndexAtStartup`), and with the monitor enabled its cache is loaded.
- A second `onReady` runs nothing again.
- An unreachable connection when late: `onReady` completes without throwing, `StartupFailureCallback` is called, the
  connectivity state is unhealthy.
- Static connection strings: unchanged (existing tests, plus one host test that the routine still runs in
  `UseMongoDB`).
- Full suite and CI set stay green.
