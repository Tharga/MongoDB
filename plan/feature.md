# Feature: wait for the next document in priority order (GitHub #224)

Branch: `feature/wait-for-sort`. Spec: `$DOC_ROOT/Tharga/plans/Toolkit/MongoDB/planned/wait-for-sort.md` (requested
2026-08-26). Additive API plus one behaviour change: `MAJOR_MINOR` 2.24 -> **2.25**.

## Goal

A background worker should block until the next job in a priority order is free, in one call. Today `PickFor*`
sorts but returns at once when nothing is free, and `WaitFor*` blocks but only for one named document, so every
priority-queue consumer writes its own poll loop around `PickForUpdateAsync`.

## Scope

- Two overloads on `ILockableRepositoryCollection` and `LockableRepositoryCollectionBase`, sort only:
  `WaitForUpdateAsync(PickOptions<TEntity> pickOptions, TimeSpan? lockTimeout = null, TimeSpan? waitTimeout = null,
  string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, CancellationToken cancellationToken
  = default)` and the same for `WaitForDeleteAsync`. They match every document in the collection; the sort-first
  acquirable one wins. The `TKey id` overloads keep their signatures.
- `WaitForLock` takes the filter and `PickOptions` as parameters: `Filter.Eq(Id, id)` for the id path (unchanged:
  `failIfLocked: true`, loop on `ShouldWait`), `Filter.Empty` for the sorted path (`failIfLocked: false`, loop while
  nothing was acquired, so no full-collection diagnostic query per poll).
- **Behaviour fix:** the wait budget is `waitTimeout ?? DefaultTimeout` and the lease is `lockTimeout ??
  DefaultTimeout`. Today the wait budget falls back to `lockTimeout` first, so `lockTimeout: 5 min, waitTimeout:
  10 s` waits five minutes. Release-note item.
- `protected virtual TimeSpan WaitRecheckInterval`: a fifth of the wait budget, clamped to [100 ms, 5 s].
- **Found in review, proposed:** the loop's `WaitHandle.WaitAny` blocks a thread-pool thread for the whole wait.
  Replace it with an asynchronous wait on the same release signal (`ThreadPool.RegisterWaitForSingleObject` into a
  task), so a waiting worker holds no thread. Same signal semantics, both paths.

## Decisions (from the spec)

- No filter or predicate on the wait: the collection is the queue. `PickForUpdateAsync(filter, pickOptions)` remains
  for narrowing.
- An empty collection waits (for work to arrive) instead of returning null, unlike the id overloads, where a missing
  document returns null.
- A document with an exception lock is never a candidate, so the wait walks past it; such documents are found through
  `GetLockedAsync(LockMode.Exception)`. Documented.
- `_releaseEvent` (static `AutoResetEvent`, wakes one waiter per release) stays; the recheck interval covers a missed
  signal. Documented.
- Out of scope: filter overloads of `WaitFor*`, a session parameter, `WaitForLockAsync` (blocking `LockAsync`),
  sorting in `LockManyAsync`, exposing `OneOption.Mode`.

## Acceptance criteria

- The sorted wait returns the sort-first document when several are free, ascending and descending, for update and
  delete; repeated waits drain in priority order.
- It blocks while every document is locked and returns the sort-first one on release; it blocks on an empty
  collection and returns a document inserted during the wait; `TimeoutException` when nothing comes within
  `waitTimeout`.
- `Sort = null` is an unordered blocking wait. An exception-locked document is skipped. An expired lock on the
  sort-first document is reclaimed. Cancellation surfaces `OperationCanceledException`.
- `waitTimeout` alone governs the wait and `lockTimeout` alone the lease, asserted both ways.
- No extra full-collection query per poll on the sorted path.
- Validation discipline from pick-sort: with `Sort` forced to null in `AcquireLockAsync`, every sort-dependent test
  fails.
- A bare `WaitForUpdateAsync(null)` on a reference-type key is a compile-time ambiguity (release note); the whole
  solution and samples compile. Every existing signature is unchanged.
- Full suite and CI set green.
