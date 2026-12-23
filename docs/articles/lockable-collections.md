# Lockable collections

`ILockableRepositoryCollection<TEntity, TKey>` is a write-protected collection — you can only update or delete documents by first taking an exclusive lock. Useful for queue-like workloads, long-running per-document workflows, and any case where two workers might race on the same record.

The lock is stored on the document itself (entity inherits `LockableEntityBase<TKey>`). It carries an actor name, an expiry timestamp, and an optional error state from a previous failed attempt. Locks auto-recover after expiry, so a crashed worker doesn't leave the document permanently stuck.

## Pick-style — decision known up front

When you already know whether you'll update or delete:

```csharp
await using var scope = await collection.PickForUpdateAsync(id);
scope.Entity.Data = "updated";
await scope.CommitAsync();        // writes the change and clears the lock

await using var del = await collection.PickForDeleteAsync(id);
await del.CommitAsync();          // deletes the document
```

Both accept `id`, `FilterDefinition<TEntity>`, or `Expression<Func<TEntity, bool>>` predicate, plus optional `timeout`, `actor`, and `completeAction` callback. Disposal without `CommitAsync` releases the lock unchanged. When the filter or predicate matches several documents, see [Choosing which document to lock](#choosing-which-document-to-lock).

## Unified lock — decide at commit time

When you need to inspect the document before deciding:

```csharp
await using var scope = await collection.LockAsync(id);
if (ShouldDelete(scope.Entity))
{
    await scope.CommitAsync(CommitMode.Delete);
}
else
{
    var updated = scope.Entity with { Data = "updated" };
    await scope.CommitAsync(CommitMode.Update, updated);
}
```

`AbandonAsync()` releases without changes. `SetErrorStateAsync(ex)` records an exception on the lock so retries can see what failed previously. Disposal without commit calls `AbandonAsync`. Same semantics as `PickFor*` — both go through the same internal acquire-lock primitive.

## Choosing which document to lock

The filter and predicate overloads lock **an arbitrary matching document**. When several match and the order matters — a work queue processed by priority, oldest-first, or lowest-sequence-first — pass a `PickOptions<TEntity>` with a `Sort`:

```csharp
var byPriority = Builders<JobEntity>.Sort
    .Ascending(x => x.Year)
    .Ascending(x => x.Type);

await using var scope = await collection.PickForUpdateAsync(
    x => x.Ready,
    new PickOptions<JobEntity> { Sort = byPriority },
    timeout: TimeSpan.FromMinutes(5));
```

The sort orders the *matching* documents; it never widens the match. Selection stays a single atomic `findOneAndUpdate`, so ordering costs nothing in safety — two workers racing on the same sort-first document still produce exactly one winner. The loser does not block: its filter re-evaluates against the now-locked document, so it takes the next one in order, or gets `null` once nothing is left to lock.

Already-locked documents are skipped, so repeated picks walk the queue in order. A document whose lock has **expired** is still a candidate, and if it sorts first it is reclaimed first.

Available on the filter and predicate overloads of `PickForUpdateAsync`, `PickForDeleteAsync` and `LockAsync`. The `id` overloads take no `PickOptions` — a single document has nothing to order. `LockManyAsync` likewise: it acquires in key order on purpose, to avoid AB/BA deadlocks between concurrent leases.

An index covering the sort keys matters here as much as for any query — without one, each pick sorts the matching set in memory.

## Waiting for the next document in order

`PickFor*` returns `null` at once when nothing can be locked. A worker that should block until the next job is free uses the sorted `WaitForUpdateAsync` / `WaitForDeleteAsync`, which take only a `PickOptions<TEntity>`:

```csharp
while (!stoppingToken.IsCancellationRequested)
{
    try
    {
        await using var scope = await collection.WaitForDeleteAsync(
            new PickOptions<JobEntity> { Sort = byPriority },
            lockTimeout: TimeSpan.FromMinutes(5),  // the lease on the job once it is taken
            waitTimeout: TimeSpan.FromMinutes(1),  // how long to wait for one
            cancellationToken: stoppingToken);

        await RunAsync(scope.Entity);
        await scope.CommitAsync();                 // deletes the job
    }
    catch (TimeoutException)
    {
        // Nothing became free within the minute: wait again.
    }
}
```

- **Every document in the collection is a candidate.** There is no filter: the collection is the queue. To narrow the candidates, loop on `PickForUpdateAsync(filter, pickOptions)` yourself.
- **An empty collection is waited on** until a document arrives. It does not return `null`, unlike the `id` overloads, which return `null` for a document that does not exist.
- **`waitTimeout` bounds the wait** (then `TimeoutException`) and **`lockTimeout` is the lease** once locked. Both default to the collection's `DefaultTimeout` (30 s). Since 2.25 this holds for the `id` overloads too: before, the wait fell back to `lockTimeout` first, so a call passing only `lockTimeout` waited that long. It now waits `waitTimeout`, or the default.
- **A document with an exception lock is never picked**; the wait walks past it. Find those with `GetLockedAsync(LockMode.Exception)`.
- **A released lock wakes one waiter.** A waiter that misses the signal, or waits for a new document (an insert sends none), checks again every fifth of its wait, between 100 ms and 5 s; override `GetWaitRecheckInterval` to tune it. A waiting call holds no thread.
- **No session parameter**: a transaction would stay open for the whole wait.
- With a reference-type key, a bare `WaitForUpdateAsync(null)` is ambiguous between the `id` and `PickOptions` overloads. Name the argument.

## Multi-document lease

To inspect several documents and decide each one's fate before committing them all:

```csharp
await using var lease = await collection.LockManyAsync(new[] { id1, id2, id3 });

foreach (var doc in lease.Documents)
{
    if (ShouldDelete(doc))
        lease.MarkForDelete(doc.Id);
    else if (HasChanges(doc))
        lease.MarkForUpdate(doc with { Data = "..." });
    // else: leave unmarked — released unchanged at commit
}

var summary = await lease.CommitAsync();
// summary.Updated / Deleted / ReleasedUnchanged / Failures
```

Acquisition is sequential, ordered by key — so two leases targeting overlapping sets always acquire in the same order. No AB / BA deadlocks. If any acquisition fails, partial locks are rolled back.

Commit is sequential by default: each marked decision is applied in order, and per-decision failures are collected into `summary.Failures` rather than thrown. For all-or-nothing semantics, pass `transactional: true`:

```csharp
var summary = await lease.CommitAsync(transactional: true);
// All decisions land or none do. A single failed decision aborts the transaction.
```

Transactional commit requires a replica set or sharded MongoDB cluster (see [Transactions](transactions.md)).

`LockManyAsync` also accepts a `FilterDefinition<TEntity>` or an `Expression<Func<TEntity, bool>>` — both resolve to an id list at acquire time.

## Inspecting and seeding lock state

Read the current lock on an entity with `GetLockInfo()` — it returns the `Lock` (actor, expiry, and any `ExceptionInfo` from a previous failed attempt), or `null` when the document is unlocked:

```csharp
var info = entity.GetLockInfo();
if (info?.ExceptionInfo != null)
{
    // the previous attempt failed — inspect info.ExceptionInfo.Message
}
```

The lifecycle of that lock is owned by the collection — `PickFor*` / `LockAsync` acquire it and `CommitAsync` / `SetErrorStateAsync` update it. But the `Lock` type is publicly constructible and can be attached to an entity in memory with `WithLock`, which is useful for **unit-testing** code that reads `GetLockInfo()` / routes errors, without a live database:

```csharp
var locked = entity.WithLock(new Lock
{
    LockKey = Guid.NewGuid(),
    LockTime = DateTime.UtcNow,
    ExpireTime = DateTime.UtcNow.AddMinutes(5),
    ExceptionInfo = new ExceptionInfo { Message = "boom" }
});

locked.GetLockInfo().ExceptionInfo.Message.Should().Be("boom");
```

To exercise the error-routing path (`SetErrorStateAsync`) in a unit test, build a scope over an in-memory entity with `EntityScopeBuilder.Build(entity, releaseAction)` and assert on what the release action receives — no mongod required.

## See also

- [Transactions](transactions.md) — combining locks with multi-collection atomicity
- [API: ILockableRepositoryCollection&lt;TEntity, TKey&gt;](xref:Tharga.MongoDB.Lockable.ILockableRepositoryCollection`2)
- [API: DocumentLease&lt;TEntity&gt;](xref:Tharga.MongoDB.Lockable.DocumentLease`1)
