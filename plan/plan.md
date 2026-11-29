# Plan: index assurance race (#207)

See `feature.md` for cause, scope, decisions and acceptance criteria.

## Steps

- [x] **0. NuGet update** — `aa2b7d4 chore(deps): nuget update`. Snappier 1.3.1→1.3.3, SourceLink
      10.0.404→11.0.100 (CI builds on the .NET 11 SDK), Swashbuckle 10.3.1→11.0.1 (HostSample, defaults
      only). Not taken: MongoDB.Driver held at 3.9.0 (#158); Microsoft.Extensions 11.0.0 stays off
      net10.0 and the .NET 10 samples. Build 0 warnings; 1830 tests, 1814 passed, 16 skipped, 0 failed.
- [x] **1. Failing tests first.** `IndexAssuranceRaceTests`: 16 concurrent same-key inserts into a missing
      `CreateOnAdd` collection with a unique index; the same after a drop; the same across two factories
      with separate `InitiationLibrary` instances on one database. On the old code all three failed on
      every run: all 16 inserts landed (`found 16L`), reproducing #207 exactly.
- [x] **2. Awaitable assurance.** New `Internals/IndexAssurance` holds the per-collection state:
      the first assurance (and the first after `ResetIndexAssured`) is a shared task every caller awaits.
      `IInitiationLibrary.ShouldInitiateIndex` is replaced by `AssureIndexAsync(..., Func<Task> assure,
      bool force)`; `InitiationInfo.IndexAssured` is gone. Recheck and forced runs do not hold other
      callers (D1); a forced run waits for a first assurance in progress so two never overlap. A failed
      assurance resets and its waiters get the exception (D2). `IndexAssuranceTests` (8 unit tests);
      `InitiationLibraryTests` moved off the removed method. Race tests green 10/10 across both targets;
      full suite 1852 total, 1836 passed, 16 skipped, 0 failed.
      **Found on the way, not in scope:** `FailedIndexRecheckService` never retries anything.
      Nothing in production calls `RecheckInitiateIndex`, so its `RestoreIndexAsync(force: false)` reaches
      an already-assured collection and returns. Behaviour kept as is; to be filed as its own issue.
- [x] **3. Startup pass.** New `Internals/StartupIndexAssurance.AssureMissingUniqueIndexesAsync` runs first
      in the `AssureIndexAtStartup` task: for each registered static collection (same "no ctor takes
      `DatabaseContext`" rule as the monitor), resolved in its own scope, it calls the new internal
      `RepositoryCollectionBase.AssureMissingUniqueIndexAsync()` (Disk; Lockable delegates), which creates a
      missing collection with its indexes only when it declares a unique index. It does not need the monitor.
      `StartupIndexAssuranceTests` (4). Shared test helper `Support/TestMongoDbServiceFactory`. Full suite
      1860 total, 1844 passed, 16 skipped, 0 failed.
      **Monitor disabled:** the existing monitor-based pass does nothing then (`DatabaseNullMonitor` lists no
      collections), so existing collections get no startup assurance. Pre-existing; left as is, worth noting
      in the docs. The new missing-collection pass runs either way.
- [x] **4. Visible failure.** `IndexFailure.IsUnique` (public, `init`, default false), passed from the three
      create-failure sites (ByName / BySchema / DropCreate) through `LogIndexOperationFailure` to
      `AddFailedInitiateIndex(..., bool isUnique = false)`; `InitiationInfo.FailedIndices` now stores the
      `IndexFailure` itself. New public `MongoDbUniqueIndexHealthCheck` and
      `AddMongoDbUniqueIndexes(name = "mongodb-unique-indexes", failureStatus = Degraded, tags)` (D3):
      reports failed *create* of a unique index, names `server.database.collection` and the index in
      description and data; in-process, stated in the XML docs. `UniqueIndexHealthCheckTests` (6, one
      against MongoDB with real duplicates). Full suite 1872 total, 1856 passed, 16 skipped, 0 failed.
- [x] **5. Wrap-up for testing.** Full suite green on both targets (1872 / 1856 passed / 16 skipped / 0
      failed), build 0 warnings. Branch pushed to `origin/fix/index-assurance-race` (`7a541ff`); no PR yet.
- [ ] **6. Close-out (after the user accepts).** NuGet re-check; README + docs; `Requests.md` follow-up for
      `Tharga.Team.MongoDB`; comment on #207; archive `feature.md` to `done/`; `git rm -r plan`;
      `fix: index assurance race complete`; open the PR with `Closes #207`; minor version bump.
      Also file the recheck-sweep finding (step 2) as its own issue, once the user agrees.

## Docs needed at close

- `README.md`: health checks section (new index check); `AssureIndexAtStartup` now covers missing
  collections with a unique index; note that concurrent first writes wait for index assurance.
- `docs/articles/getting-started.md` / `monitoring.md`: same content where they cover health checks and
  startup index assurance (check which one does).

## Last session

2026-11-29 — D1–D3 confirmed. Steps 0–5 done in one session: the race reproduced (16 of 16 duplicate
inserts landed), fixed, startup pass and health check added, branch pushed. Next: the user tests from
`origin/fix/index-assurance-race`; on their word, step 6 (close-out and PR).
