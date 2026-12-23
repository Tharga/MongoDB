using MongoDB.Bson;
using MongoDB.Driver;
using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;

namespace Tharga.MongoDB.Lockable;

public interface ILockableRepositoryCollection<TEntity, TKey> : IRepositoryCollection<TEntity, TKey>
    where TEntity : LockableEntityBase<TKey>
{
    event EventHandler<LockEventArgs<TEntity>> LockEvent;

    //Update
    Task<long> UpdateUnlockedAsync(Expression<Func<TEntity, bool>> predicate, UpdateDefinition<TEntity> update);
    Task<long> UpdateUnlockedAsync(FilterDefinition<TEntity> filter, UpdateDefinition<TEntity> update);

    //Delete
    Task<TEntity> DeleteOneUnlockedAsync(Expression<Func<TEntity, bool>> predicate, OneOption<TEntity> options = null);
    Task<TEntity> DeleteOneUnlockedAsync(FilterDefinition<TEntity> filter, OneOption<TEntity> options = null);

    Task<long> DeleteManyUnlockedAsync(Expression<Func<TEntity, bool>> predicate = null);
    Task<long> DeleteManyUnlockedAsync(FilterDefinition<TEntity> filter);
    Task<long> DeleteManyAsync(DeleteMode deleteMode, Expression<Func<TEntity, bool>> predicate = null);

    //Lock
    Expression<Func<TEntity, bool>> UnlockedOrExpiredFilter { get; }
    Expression<Func<TEntity, bool>> LockedOrExceptionFilter { get; }
    Expression<Func<TEntity, bool>> ExceptionFilter { get; }
    Expression<Func<TEntity, bool>> LockedFilter { get; }

    IAsyncEnumerable<TEntity> GetUnlockedAsync(Expression<Func<TEntity, bool>> predicate = null, Options<TEntity> options = null, CancellationToken cancellationToken = default);
    IAsyncEnumerable<TEntity> GetUnlockedAsync(FilterDefinition<TEntity> filter, Options<TEntity> options = null, CancellationToken cancellationToken = default);

    Task<EntityScope<TEntity, TKey>> PickForUpdateAsync(TKey id, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null);
    Task<EntityScope<TEntity, TKey>> PickForUpdateAsync(FilterDefinition<TEntity> filter, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null);
    Task<EntityScope<TEntity, TKey>> PickForUpdateAsync(Expression<Func<TEntity, bool>> predicate = null, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null);

    /// <summary>
    /// Picks a document matched by <paramref name="filter"/> for update, using <paramref name="pickOptions"/>
    /// to decide which one is locked when several match.
    /// </summary>
    Task<EntityScope<TEntity, TKey>> PickForUpdateAsync(FilterDefinition<TEntity> filter, PickOptions<TEntity> pickOptions, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null);

    /// <summary>
    /// Picks a document matched by <paramref name="predicate"/> for update, using <paramref name="pickOptions"/>
    /// to decide which one is locked when several match.
    /// </summary>
    Task<EntityScope<TEntity, TKey>> PickForUpdateAsync(Expression<Func<TEntity, bool>> predicate, PickOptions<TEntity> pickOptions, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null);

    Task<EntityScope<TEntity, TKey>> PickForDeleteAsync(TKey id, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null);
    Task<EntityScope<TEntity, TKey>> PickForDeleteAsync(FilterDefinition<TEntity> filter, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null);
    Task<EntityScope<TEntity, TKey>> PickForDeleteAsync(Expression<Func<TEntity, bool>> predicate = null, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null);

    /// <summary>
    /// Picks a document matched by <paramref name="filter"/> for delete, using <paramref name="pickOptions"/>
    /// to decide which one is locked when several match.
    /// </summary>
    Task<EntityScope<TEntity, TKey>> PickForDeleteAsync(FilterDefinition<TEntity> filter, PickOptions<TEntity> pickOptions, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null);

    /// <summary>
    /// Picks a document matched by <paramref name="predicate"/> for delete, using <paramref name="pickOptions"/>
    /// to decide which one is locked when several match.
    /// </summary>
    Task<EntityScope<TEntity, TKey>> PickForDeleteAsync(Expression<Func<TEntity, bool>> predicate, PickOptions<TEntity> pickOptions, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null);

    Task<EntityScope<TEntity, TKey>> WaitForUpdateAsync(TKey id, TimeSpan? lockTimeout = null, TimeSpan? waitTimeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, CancellationToken cancellationToken = default);
    Task<EntityScope<TEntity, TKey>> WaitForDeleteAsync(TKey id, TimeSpan? lockTimeout = null, TimeSpan? waitTimeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Waits until a document in the collection can be locked for update, and locks the first one in the order of
    /// <see cref="PickOptions{TEntity}.Sort"/> (any one when no sort is given). Every document in the collection is a
    /// candidate: use it where the collection is a queue. An empty collection is waited on until a document arrives,
    /// rather than returning null. A document with an exception lock is never picked; find those with
    /// <c>GetLockedAsync(LockMode.Exception)</c>.
    /// <paramref name="waitTimeout"/> bounds the wait and throws <see cref="TimeoutException"/> when it runs out;
    /// <paramref name="lockTimeout"/> is the lease on the document once locked. Both default to the collection's
    /// default timeout. Takes no session: a transaction would be held open for the whole wait.
    /// </summary>
    Task<EntityScope<TEntity, TKey>> WaitForUpdateAsync(PickOptions<TEntity> pickOptions, TimeSpan? lockTimeout = null, TimeSpan? waitTimeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Waits until a document in the collection can be locked for delete, and locks the first one in the order of
    /// <see cref="PickOptions{TEntity}.Sort"/>. Same semantics as the sorted
    /// <see cref="WaitForUpdateAsync(PickOptions{TEntity}, TimeSpan?, TimeSpan?, string, Func{CallbackResult{TEntity}, Task}, CancellationToken)"/>.
    /// </summary>
    Task<EntityScope<TEntity, TKey>> WaitForDeleteAsync(PickOptions<TEntity> pickOptions, TimeSpan? lockTimeout = null, TimeSpan? waitTimeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Locks a single document without pre-committing to update-vs-delete. The decision is taken at commit time
    /// via <see cref="LockScope{TEntity, TKey}.CommitAsync(CommitMode, TEntity)"/>.
    /// </summary>
    Task<LockScope<TEntity, TKey>> LockAsync(TKey id, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null);

    /// <summary>
    /// Locks a single document matched by <paramref name="filter"/> without pre-committing to update-vs-delete.
    /// </summary>
    Task<LockScope<TEntity, TKey>> LockAsync(FilterDefinition<TEntity> filter, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null);

    /// <summary>
    /// Locks a single document matched by <paramref name="filter"/> without pre-committing to update-vs-delete,
    /// using <paramref name="pickOptions"/> to decide which one is locked when several match.
    /// </summary>
    Task<LockScope<TEntity, TKey>> LockAsync(FilterDefinition<TEntity> filter, PickOptions<TEntity> pickOptions, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null);

    /// <summary>
    /// Locks a single document matched by <paramref name="predicate"/> without pre-committing to update-vs-delete.
    /// </summary>
    Task<LockScope<TEntity, TKey>> LockAsync(Expression<Func<TEntity, bool>> predicate = null, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null);

    /// <summary>
    /// Locks a single document matched by <paramref name="predicate"/> without pre-committing to update-vs-delete,
    /// using <paramref name="pickOptions"/> to decide which one is locked when several match.
    /// </summary>
    Task<LockScope<TEntity, TKey>> LockAsync(Expression<Func<TEntity, bool>> predicate, PickOptions<TEntity> pickOptions, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null);

    /// <summary>
    /// Locks multiple documents identified by <paramref name="ids"/>. Acquisition is sequential and ordered by key
    /// to avoid AB / BA deadlocks; if any acquisition fails, locks acquired so far are released and the failure
    /// is propagated (the lease never returns half-acquired). Per-document commit decisions are staged on the
    /// returned <see cref="DocumentLease{TEntity, TKey}"/>.
    /// </summary>
    Task<DocumentLease<TEntity, TKey>> LockManyAsync(IEnumerable<TKey> ids, TimeSpan? timeout = null, string actor = null, CancellationToken cancellationToken = default, IClientSessionHandle session = null);

    /// <summary>
    /// Locks all documents matched by <paramref name="filter"/>. The filter is resolved to an id list at acquire time;
    /// documents added later are not locked. Otherwise behaves like <see cref="LockManyAsync(IEnumerable{TKey}, TimeSpan?, string, CancellationToken, IClientSessionHandle)"/>.
    /// </summary>
    Task<DocumentLease<TEntity, TKey>> LockManyAsync(FilterDefinition<TEntity> filter, TimeSpan? timeout = null, string actor = null, CancellationToken cancellationToken = default, IClientSessionHandle session = null);

    /// <summary>
    /// Locks all documents matched by <paramref name="predicate"/>. The predicate is resolved to an id list at acquire time.
    /// </summary>
    Task<DocumentLease<TEntity, TKey>> LockManyAsync(Expression<Func<TEntity, bool>> predicate, TimeSpan? timeout = null, string actor = null, CancellationToken cancellationToken = default, IClientSessionHandle session = null);

    IAsyncEnumerable<EntityLock<TEntity, TKey>> GetWithLockInfoAsync(FilterDefinition<TEntity> filter = null, Options<TEntity> options = null, CancellationToken cancellationToken = default);
    IAsyncEnumerable<EntityLock<TEntity, TKey>> GetLockedAsync(LockMode lockMode, FilterDefinition<TEntity> filter = null, Options<TEntity> options = null, CancellationToken cancellationToken = default);
    IAsyncEnumerable<EntityLock<TEntity, TKey>> GetExpiredAsync(FilterDefinition<TEntity> filter = null, Options<TEntity> options = null, CancellationToken cancellationToken = default);

    Task<EntityChangeResult<TEntity>> ReleaseOneAsync(TKey id, ReleaseMode mode);
    Task<long> ReleaseManyAsync(ReleaseMode mode);
}

public interface ILockableRepositoryCollection<TEntity> : ILockableRepositoryCollection<TEntity, ObjectId>
    where TEntity : LockableEntityBase<ObjectId>
{
}