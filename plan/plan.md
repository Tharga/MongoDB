# Plan: wait for the next document in priority order (#224)

## Steps

- [x] 0. File the GitHub issue (text confirmed by the user) and confirm this plan; no code before this
- [x] 1. NuGet pass: `dotnet outdated` shows only the known baseline (MongoDB.Driver held for #158, the intended
       per-framework Microsoft.* entries), so nothing to update; recorded here
- [x] 2. Tests, red first: `Lockable/WaitForSortTests.cs` per the acceptance criteria; retarget the two
       `WaitForLockedEntityThatIs*` tests in `WaitForUpdateTests` and `WaitForDeleteTests` at `waitTimeout`
- [x] 3. Generalize `WaitForLock` (filter, `PickOptions`, id vs sorted loop), the `waitTimeout` fix,
       `WaitRecheckInterval`, the asynchronous wait; add the two overloads with XML docs
- [x] 4. Validate: force `Sort = null` in `AcquireLockAsync` temporarily, every sort-dependent test must fail
- [x] 5. Verify: full suite, CI set, build warnings, samples compile, `dotnet outdated`
- [x] 6. Docs: `docs/articles/lockable-collections.md`, README; bump `MAJOR_MINOR` to 2.25
- [~] 7. Close-out (waiting for the user's go-ahead to push)

## Notes

- Step 0: issue #224 filed 2026-12-23 with the confirmed text; plan confirmed, including the asynchronous wait.
- Step 1: `dotnet outdated` shows the 9 known lines only (driver held for #158, intended per-framework Microsoft.*).
- Step 2: `WaitForSortTests` (15, Database), two id-path tests in `WaitForUpdateTests` (`LockTimeoutDoesNotStretchTheWait`,
  `ShortLeaseDoesNotCutTheWait`), `WaitHandleExtensionsTests` (5, no server). The four `WaitForLockedEntityThatIs*`
  tests moved to `waitTimeout:`. The overloads went in as stubs and the helper as a blocking wait, so red was real:
  21 of 31 failed (15 sorted, both id-path timeout tests: one ran into its 10 s guard, one timed out at the 1 s lease;
  4 helper tests). The existing wait tests passed.
- Step 3: `WaitForLockAsync(filter, pickOptions, sorted, ...)` behind all four `WaitFor*`. Wait budget
  `waitTimeout ?? DefaultTimeout`, lease `lockTimeout ?? DefaultTimeout`. Id path `failIfLocked: true`, final on
  `!ShouldWait` (message unchanged); sorted path `failIfLocked: false`, final once a document is locked, own timeout
  message. `GetWaitRecheckInterval(waitTimeout)` is a protected virtual method (the spec said property; it needs the
  budget): a fifth, clamped to [100 ms, 5 s]. `Internals/WaitHandleExtensions.WaitOneAsync` waits on the release
  signal through `ThreadPool.RegisterWaitForSingleObject`, so no thread is held; one signal still wakes one waiter.
- Step 4: with `Sort` forced to null in `AcquireLockAsync`, exactly the 6 sort-dependent tests failed (ascending and
  descending for both modes, the drain, the expired-first reclaim); the 9 survivors do not depend on order. With the
  sorted path's `failIfLocked` forced to true, the poll test saw 7 diagnostic reads in one second and failed. Both
  reverted.
- Step 5: build 0 warnings (samples included, so no bare-null ambiguity anywhere); CI set 613 per framework (608 + 5);
  full suite 1051 per framework (8 skipped); `dotnet outdated` unchanged.
- Step 6: lockable-collections.md and README "Waiting for the next document in order" after "Choosing which document
  to lock": a worker loop, candidates, empty collection, the two timeouts and the 2.25 change for id waits, exception
  locks, the release signal and recheck, no session, the reference-type null ambiguity. `MAJOR_MINOR` 2.25.
- Not done, follow-ups: an insert does not signal waiters (they find it at the next recheck, at most 5 s); filter
  overloads; a blocking `LockAsync`.
