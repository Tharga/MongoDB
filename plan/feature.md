# Fix: writes go ahead before a new collection's unique index exists (#207)

GitHub: [Tharga/MongoDB#207](https://github.com/Tharga/MongoDB/issues/207) · Branch: `fix/index-assurance-race` · Importance: Critical

## Goal

No write lands in a collection before that collection's declared indexes have been assured in the
process, including on first use of a collection that does not exist yet. Concurrent first writes that
rely on a unique index (insert-if-missing) must leave exactly one document, and the index must be built.

## Cause (verified against master `ed48db0`)

- `InitiationLibrary.ShouldInitiateIndex` (`Internals/InitiationLibrary.cs:34-37`) flips `IndexAssured`
  to true *before* `UpdateIndicesAsync` runs. One caller builds the indexes; every other caller returns
  false at once and writes.
- For an existing collection this is harmless: `FetchCollectionAsync` assures inside the fetch lock
  (`Disk/DiskRepositoryCollectionBase.cs:1533-1543`), and the collection is only pooled afterwards.
- For a missing collection under `CreateOnAdd` (the default, `Internals/RepositoryConfiguration.cs:54`)
  nothing is assured at fetch. The first Create/Update assures through `OperationIndexManagement`
  (`:339-342`) outside any lock, so concurrent writes run before the index exists. Duplicates land, the
  unique index then fails with E11000 and stays failed.
- The same window reopens after a drop (`DropCollectionCoreAsync` → `ResetIndexAssured`, `:1410`).
- `AssureIndexAtStartup` walks `IDatabaseMonitor.GetInstancesAsync`, which lists collections that exist
  (`MongoDbRegistrationExtensions.cs:463`, `DatabaseMonitor.cs:370-397`), so a fresh database is skipped.
- `MongoDbHealthCheck` reports connectivity only, so a failed unique index is invisible.

## Scope

1. **Writes wait for the assurance in progress.** The first assurance in a process (and the one after a
   drop) is a per-collection task that every Create/Update awaits. Once complete the cost is an awaited
   completed task.
2. **Startup pass covers missing collections that declare a unique index.** With `AssureIndexAtStartup`,
   registered static collections that are not in the database yet and declare a unique index are created
   with their indexes. Collections without a unique index keep `CreateOnAdd` behaviour.
3. **A failed unique index is visible.** `IndexFailure` gains `IsUnique`; a new opt-in health check
   reports a failed unique index (Degraded by default, configurable).

## Decisions (proposed, to confirm)

- **D1 — What writes wait for.** Writes wait for the first assurance and the one after a drop. They do
  **not** wait for a background recheck of an already-failed index (`FailedIndexRecheckService`) or a
  forced restore (`TouchAsync`/`RestoreIndexAsync(force: true)`). Retrying an index that failed on
  duplicates can take a full collection scan, and holding writes for it protects nothing once the
  duplicates are already there.
- **D2 — When the assurance throws** (connection error, invalid index definition): the state resets so
  the next write tries again, and the writes that were waiting get the same exception instead of writing
  without the index. Today the flag stays set and the indexes are never assured again in that process.
  Consequence: an invalid index definition (duplicate or missing names) now fails every write to that
  collection, not only the first one per process.
- **D3 — Health check is a separate registration**, not a new parameter on `AddMongoDb(...)`, so callers
  compiled against the current signature do not break.
- **Version:** new public API (`IndexFailure.IsUnique`, the health check) → minor bump.

## Out of scope

- Cleaning up duplicates already in a consumer's database (consumer side).
- Persisting failed-index state across processes (the existing `planned/index-failure-persistence.md`).
- Changing when collections without a unique index are created.

## Acceptance criteria

- [ ] N concurrent inserts with the same unique key into a collection that does not exist (default
      `CreateOnAdd`) leave exactly one document; the others fail with a duplicate-key error; the unique
      index exists; `GetFailedIndices()` is empty. The test fails on master and passes on the branch.
- [ ] The same holds after the collection is dropped and written again.
- [ ] The same holds with two independent initiation libraries on one database (two processes).
- [ ] A recheck or forced restore of a failed index does not hold writes.
- [ ] A throwing assurance resets, and the next write assures again.
- [ ] `AssureIndexAtStartup` creates a missing static collection that declares a unique index, with the index.
- [ ] The opt-in health check reports Degraded when a unique index has failed, Healthy otherwise, and names
      the collection and index in its data.
- [ ] Full suite green on net10.0 and net11.0; build has 0 warnings.

## Done condition

Acceptance criteria met, README and docs updated, #207 closed through the PR with what shipped, and a
`## Follow-up` entry in `Requests.md` for `Tharga.Team.MongoDB` (the reporter's consumer, a Tharga project).
