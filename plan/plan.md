# Plan: failed-index retry (#208)

See `feature.md` for cause, scope, decisions and acceptance criteria.

## Steps

- [x] **0. NuGet update** — nothing to apply: `dotnet outdated` lists only `MongoDB.Driver` 3.9.0 → 3.14.1,
      held for Cosmos DB server 4.2 (#158). No commit.
- [x] **1. Failing tests first.** `FailedIndexRecheckService.RunOnceAsync` extracted from the loop (no
      behaviour change). `FailedIndexRecheckSweepTests` (Database): a real `DatabaseMonitor` over the real
      factory, mocked cache and provider, one tick per test. `FailedIndexRecheckTests` gained two mocked-monitor
      tick tests (no database). On the old code three failed: the index was never created (`{"_id_"}` only),
      and the restore was called with `force: false`.
- [x] **2. Sweep retries.** `RestoreIndexAsync(info, force: true)` (D1). Single-index tick test green; the
      two-index one still failed, as expected, on the first-failure abort.
- [x] **3. Attempt all, then throw.** The three `UpdateIndicesBy*Async` loops record the first failure
      (`firstFailure ??= e` when throwing) and rethrow it with `ExceptionDispatchInfo` after the loop and the
      index-updated event (D2). New test: a forced restore still throws `MongoCommandException` (code 11000)
      after building the other index. Full suite 1882 total, 1866 passed, 16 skipped, 0 failed.
- [x] **4. Docs.** README *Index assurance at startup, and failed indexes*: the "does not currently retry"
      line is replaced by what the sweep does (interval, `null` to disable, does not hold writes, needs the
      monitor), plus a paragraph that a reporting restore tries every index before it throws. No version
      number in the text: the 2.22.0 release run is still waiting for approval, so this fix's version is open.
      `docs/articles` has nothing on the sweep.
- [x] **5. Wrap-up for testing.** Full suite green on both targets (1882 / 1866 passed / 16 skipped /
      0 failed), build 0 warnings. Branch pushed to `origin/fix/failed-index-recheck-retry`; no PR yet.
- [ ] **6. Close-out (after the user accepts).** Same sequence as #207: NuGet re-check, records, archive
      `feature.md` to `done/`, `git rm -r plan`, `fix: failed-index retry complete`, PR with `Closes #208`.

## Last session

2026-11-29 — #209 (#207) merged as `37fef2e`; its 2.22.0 release run is waiting for manual approval of the
`release` environment. D1–D3 confirmed; steps 0–5 done, branch pushed. Next: the user tests from
`origin/fix/failed-index-recheck-retry`; on their word, step 6 (close-out and PR). At close-out, also
correct the Tharga.Team follow-up in `Requests.md`, which says the hourly retry does not retry.
