# Plan: run the startup steps when connection strings arrive late (#181)

## Steps

- [x] 0. Confirm the plan with the user (confirmed 2026-12-23). Branch fast-forwarded to origin/master `6824b6a`
       (the #222 merge) before any code
- [x] 1. Tests, red first: host-based Database tests (`AddMongoDB` + `UseMongoDB`), stand-in
       `IMongoDbFirewallStateService`, `127.0.0.1` URL, late and static paths, monitor on and off, unreachable case
- [x] 2. Extract the startup routine from `UseMongoDB`; invoke `ReadyCallback` from `UseMongoDB` with a once-only
       `onReady`; move the monitor's cache load into the routine
- [x] 3. Verify: full suite, CI set, build warnings, `dotnet outdated`
- [x] 4. Docs: `ReadyCallback` and `UseMongoOptions` XML docs, README startup connectivity section
- [~] 5. Close-out (waiting for the user's go-ahead to push)

## Notes

- Step 1: `ReadyCallbackStartupTests` (9, Database, non-parallel collection). A real host built with
  `Host.CreateApplicationBuilder` (no defaults), `AddMongoDB` + `UseMongoDB(WaitToComplete)`, a registered collection
  with a unique index and `AssureIndexAtStartup`, a configuration tree with a Classic `AccessInfo`, a counting
  stand-in for `IMongoDbFirewallStateService`, and the local MongoDB as `127.0.0.1` so the firewall step is not
  skipped as localhost. Red: 5 of 9 failed. With the monitor off the callback was never invoked (0 calls, so the
  ready signal was null); with it on, the signal only loaded the cache (no connectivity results). The 4 controls
  (callback once with the monitor on, nothing before ready, static path runs the steps, static `FailFast` throws)
  passed.
- Step 2: `UseMongoDB` keeps the static path's order and conditions (firewall, connectivity, monitor start with cache
  load, index assure) through three helpers: `OpenFirewallAndCheckConnectivityAsync`, `AssureIndexesAtStartupAsync`
  and, for late strings, `RunStartupWhenReadyAsync` (the same steps with `DatabaseMonitor.LoadCacheWhenReadyAsync`
  between). Late: the monitor starts at once without loading its cache; `UseMongoDB` invokes `ReadyCallback` once
  with `() => startup.Value` over a `Lazy<Task>`, so a later signal gets the first run's task. Firewall names: empty
  when late means read when ready. `OpenFirewall` is true in both paths. Late `FailFast` degrades (logs Critical,
  awaits `StartupFailureCallback`, warns). The late routine catches everything and logs it, so the task never faults.
  The monitor is resolved lazily so the static path constructs it at the same point as before.
- With the monitor off, `DatabaseNullMonitor` is registered, so the index-restore pass finds nothing and logs no error.
- `GetDatabaseConfigurationNames` still leaves out the implicit "Default" when `ReadyCallback` is set (only names
  from `ConnectionStrings` and the configuration tree); unchanged.
- Step 3 (on the final build, after the lazy monitor change): build 0 warnings; new tests 9/9 per framework; CI set
  608 per framework (unchanged, the new tests are Database); full suite 1029 per framework (8 skipped);
  `dotnet outdated` unchanged (the 9 known lines). No Requests.md rows.
- Version: no new API; latest tag 2.23.0, so this rides in 2.24.0.
