# Fix: the background failed-index retry never retries (#208)

GitHub: [Tharga/MongoDB#208](https://github.com/Tharga/MongoDB/issues/208) · Branch: `fix/failed-index-recheck-retry` · Importance: Important

## Goal

The periodic sweep behind `DatabaseOptions.FailedIndexRecheckInterval` (on by default, hourly) re-attempts
every recorded failed index, so an index whose cause has been fixed (duplicates removed) is created without a
restart, without holding writes, and without one still-failing index blocking the others.

## Cause (verified against master `37fef2e`)

- Each tick calls `IDatabaseMonitor.RestoreIndexAsync(info, force: false)`
  (`Internals/FailedIndexRecheckService.cs:53`). It reaches `AssureIndex(collection, forceAssure: false,
  throwOnException: true)`, which only runs the first assurance in a process. A collection with a recorded
  failure has always had that, so the call returns at once.
- `IInitiationLibrary.RecheckInitiateIndex`, which would let it run again, has no caller since #110
  (`66f5b66`, 2.10.14) removed `ArmRecheckInvalidIndex`.
- Second defect on the same path: with `throwOnException: true` every index-update loop
  (`UpdateIndicesByNameAsync`, `...BySchemaAsync`, `...ByDropCreateAsync`) rethrows at the first failing
  index, so the indexes after it are not attempted. A collection with two failed indexes can only recover
  the second once the first is fixed. The same applies to `RestoreIndexAsync` from the Blazor dialog, the
  MCP tool and `RestoreAllIndicesAsync`.
- The service's tests cover the library primitives only, so neither was caught.

## Scope

1. The sweep re-attempts with `RestoreIndexAsync(info, force: true)`.
2. A throwing index update attempts every index, then throws the first failure.
3. Docs: the README stops saying the retry does not work and says what it needs.

## Decisions (proposed, to confirm)

- **D1 — Forced restore, not the recheck flag.** The flag set by `RecheckInitiateIndex` is consumed by
  whichever caller assures next, which can be a write; that write would then build the index inline. A
  forced restore keeps the work on the sweep, does not hold writes, and waits for a first assurance in
  progress (#207). The sweep already visits only collections with recorded failures.
  `RecheckInitiateIndex` stays on the interface, unused, because removing a public member is breaking.
- **D2 — Attempt all, then throw the first.** Same exception type as today, raised after the remaining
  indexes have been tried. Every caller that restores with throwing on gets this.
- **D3 — Monitor disabled stays out of scope.** The sweep finds collections through the monitor; with it
  disabled (`DatabaseNullMonitor`) the sweep has nothing to visit. Documented, not changed.
- **Version:** patch (2.22.x). No public API change.

## Out of scope

- Making the sweep work without the monitor.
- Removing `RecheckInitiateIndex` and the recheck branch of `IndexAssurance`.
- Persisting failed-index state across processes (`planned/index-failure-persistence.md`).

## Acceptance criteria

- [ ] A sweep tick against the local MongoDB (real `DatabaseMonitor`, mocked cache), run after the duplicates
      blocking a unique index are removed, creates the index and empties `GetFailedIndices()`. Fails on master.
- [ ] With two failed unique indexes where only the second can now be built, one tick creates the second and
      keeps the first recorded. Fails on master.
- [ ] A tick with no recorded failures makes no restore call; a tick with failures restores each with `force: true`.
- [ ] `RestoreIndexAsync(..., force: true)` with a still-failing index throws the same exception type as
      before, after attempting the other indexes.
- [ ] Full suite green on net10.0 and net11.0; build has 0 warnings.

## Done condition

Acceptance criteria met, README updated, #208 closed through the PR with what shipped.
