using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using Tharga.MongoDB.Disk;
using Tharga.MongoDB.Internals;

namespace Tharga.MongoDB.Lockable;

public class LockableRepositoryCollectionBase<TEntity, TKey> : RepositoryCollectionBase<TEntity, TKey>, ILockableRepositoryCollection<TEntity, TKey>, IDocumentLeaseTransactionRunner
    where TEntity : LockableEntityBase<TKey>
{
    private DiskRepositoryCollectionBase<TEntity, TKey> _disk;
    // ReSharper disable once StaticMemberInGenericType
    private static readonly AutoResetEvent _releaseEvent = new(false);

    protected LockableRepositoryCollectionBase(IMongoDbServiceFactory mongoDbServiceFactory, ILogger logger = null, DatabaseContext databaseContext = null)
        : base(mongoDbServiceFactory, logger, databaseContext)
    {
    }

    public event EventHandler<LockEventArgs<TEntity>> LockEvent;

    internal override IRepositoryCollection<TEntity, TKey> BaseCollection => Disk;
    private DiskRepositoryCollectionBase<TEntity, TKey> Disk => _disk ??= new GenericDiskRepositoryCollection<TEntity, TKey>(_mongoDbServiceFactory, _databaseContext ?? new DatabaseContext { CollectionName = CollectionName, DatabasePart = DatabasePart, ConfigurationName = ConfigurationName }, _logger, this);
    public override IEnumerable<CreateIndexModel<TEntity>> CoreIndices =>
    [
        new(Builders<TEntity>.IndexKeys.Ascending(x => x.Lock), new CreateIndexOptions { Name = nameof(LockableEntityBase.Lock) }),
        new(
            Builders<TEntity>.IndexKeys
                .Ascending(x => x.Lock.ExceptionInfo)
                .Ascending(x => x.Lock.ExpireTime)
                .Ascending(x => x.Lock.LockTime),
            new CreateIndexOptions { Name = "LockStatus" }
        )
    ];

    protected virtual TimeSpan DefaultTimeout { get; init; } = TimeSpan.FromSeconds(30);
    protected virtual bool RequireActor => true;

    /// <summary>
    /// Minimum wall-clock interval between actual database writes from <c>ExtendLockAsync</c>. Calls made
    /// within this window of the previous write are in-memory no-ops, protecting the database from a tight or
    /// irregular loop that extends the lock frequently. Default 60 seconds. Pass <c>force: true</c> to bypass.
    /// </summary>
    protected virtual TimeSpan MinLockExtendInterval => TimeSpan.FromSeconds(60);

    /// <summary>
    /// When <c>true</c> (default — resolved from <see cref="Configuration.DatabaseOptions.AllowDelayedCommit"/>),
    /// a successful <c>CommitAsync</c> is permitted even when the lease's lock has expired,
    /// provided no other writer has touched the document (<c>LockKey</c> still matches). The
    /// <c>LockKey</c> atomicity check still drives the safety guarantee.
    /// Override to <c>false</c> to pin a specific collection to strict-TTL semantics regardless
    /// of the global option — <c>CommitAsync</c> will throw <see cref="LockExpiredException"/>
    /// for any expired lease as it did before this feature.
    /// </summary>
    protected virtual bool AllowDelayedCommit => _mongoDbServiceFactory.AllowDelayedCommit;

    //Read
    public override IAsyncEnumerable<TEntity> GetAsync(Expression<Func<TEntity, bool>> predicate = null, Options<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        return Disk.GetAsync(predicate, options, cancellationToken);
    }

    public override IAsyncEnumerable<TEntity> GetAsync(FilterDefinition<TEntity> filter, Options<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        return Disk.GetAsync(filter, options, cancellationToken);
    }

    public override IAsyncEnumerable<T> GetProjectionAsync<T>(Expression<Func<TEntity, bool>> predicate = null, Options<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        return Disk.GetProjectionAsync<T>(predicate, options, cancellationToken);
    }

    public override IAsyncEnumerable<T> GetProjectionAsync<T>(FilterDefinition<TEntity> filter, Options<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        return Disk.GetProjectionAsync<T>(filter, options, cancellationToken);
    }

    public override Task<Result<TEntity, TKey>> GetManyAsync(Expression<Func<TEntity, bool>> predicate = null, Options<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        return Disk.GetManyAsync(predicate, options, cancellationToken);
    }

    public override Task<Result<TEntity, TKey>> GetManyAsync(FilterDefinition<TEntity> filter, Options<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        return Disk.GetManyAsync(filter, options, cancellationToken);
    }

    public override Task<Result<T>> GetManyProjectionAsync<T>(Expression<Func<TEntity, bool>> predicate = null, Options<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        return Disk.GetManyProjectionAsync<T>(predicate, options, cancellationToken);
    }

    public override Task<Result<T>> GetManyProjectionAsync<T>(FilterDefinition<TEntity> filter, Options<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        return Disk.GetManyProjectionAsync<T>(filter, options, cancellationToken);
    }

    public override Task<TEntity> GetOneAsync(TKey id, CancellationToken cancellationToken = default)
    {
        return Disk.GetOneAsync(id, cancellationToken);
    }

    public override Task<TEntity> GetOneAsync(Expression<Func<TEntity, bool>> predicate, OneOption<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        return Disk.GetOneAsync(predicate, options, cancellationToken);
    }

    public override Task<TEntity> GetOneAsync(FilterDefinition<TEntity> filter, OneOption<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        return Disk.GetOneAsync(filter, options, cancellationToken);
    }

    public override Task<long> CountAsync(Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default)
    {
        return Disk.CountAsync(predicate, cancellationToken);
    }

    public override Task<long> CountAsync(FilterDefinition<TEntity> filter, CancellationToken cancellationToken = default)
    {
        return Disk.CountAsync(filter, cancellationToken);
    }

    public override Task<long> EstimatedCountAsync(CancellationToken cancellationToken = default)
    {
        return Disk.EstimatedCountAsync(cancellationToken);
    }

    public override IAsyncEnumerable<TDerived> GetAsync<TDerived>(Expression<Func<TDerived, bool>> predicate = null, Options<TDerived> options = null, CancellationToken cancellationToken = default)
    {
        return Disk.GetAsync(predicate, options, cancellationToken);
    }

    public override IAsyncEnumerable<TDerived> GetAsync<TDerived>(FilterDefinition<TDerived> filter, Options<TDerived> options = null, CancellationToken cancellationToken = default)
    {
        return Disk.GetAsync(filter, options, cancellationToken);
    }

    public override Task<Result<TDerived, TKey>> GetManyAsync<TDerived>(Expression<Func<TDerived, bool>> predicate = null, Options<TDerived> options = null, CancellationToken cancellationToken = default)
    {
        return Disk.GetManyAsync(predicate, options, cancellationToken);
    }

    public override Task<Result<TDerived, TKey>> GetManyAsync<TDerived>(FilterDefinition<TDerived> filter, Options<TDerived> options = null, CancellationToken cancellationToken = default)
    {
        return Disk.GetManyAsync(filter, options, cancellationToken);
    }

    public override Task<TDerived> GetOneAsync<TDerived>(TKey id, CancellationToken cancellationToken = default)
    {
        return Disk.GetOneAsync<TDerived>(id, cancellationToken);
    }

    public override Task<TDerived> GetOneAsync<TDerived>(Expression<Func<TDerived, bool>> predicate = null, OneOption<TDerived> options = null, CancellationToken cancellationToken = default)
    {
        return Disk.GetOneAsync(predicate, options, cancellationToken);
    }

    public override Task<TDerived> GetOneAsync<TDerived>(FilterDefinition<TDerived> filter, OneOption<TDerived> options = null, CancellationToken cancellationToken = default)
    {
        return Disk.GetOneAsync(filter, options, cancellationToken);
    }

    public override Task<long> CountAsync<TDerived>(Expression<Func<TDerived, bool>> predicate = null, CancellationToken cancellationToken = default)
    {
        return Disk.CountAsync(predicate, cancellationToken);
    }

    public override Task<long> CountAsync<TDerived>(FilterDefinition<TDerived> filter, CancellationToken cancellationToken = default)
    {
        return Disk.CountAsync(filter, cancellationToken);
    }

    public override Task<decimal> SumAsync(Expression<Func<TEntity, decimal>> field, Expression<Func<TEntity, bool>> predicate = null, CancellationToken cancellationToken = default)
    {
        return Disk.SumAsync(field, predicate, cancellationToken);
    }

    public override Task<decimal> AvgAsync(Expression<Func<TEntity, decimal>> field, Expression<Func<TEntity, bool>> predicate = null, CancellationToken cancellationToken = default)
    {
        return Disk.AvgAsync(field, predicate, cancellationToken);
    }

    public override Task<TField> MinAsync<TField>(Expression<Func<TEntity, TField>> field, Expression<Func<TEntity, bool>> predicate = null, CancellationToken cancellationToken = default)
    {
        return Disk.MinAsync(field, predicate, cancellationToken);
    }

    public override Task<TField> MaxAsync<TField>(Expression<Func<TEntity, TField>> field, Expression<Func<TEntity, bool>> predicate = null, CancellationToken cancellationToken = default)
    {
        return Disk.MaxAsync(field, predicate, cancellationToken);
    }

    public override Task<long> GetSizeAsync(CancellationToken cancellationToken = default)
    {
        return Disk.GetSizeAsync(cancellationToken);
    }

    public override Task<Paging.CursorPage<TEntity>> GetPageAsync(
        int pageSize,
        Paging.PagePosition position,
        Expression<Func<TEntity, bool>> predicate = null,
        Expression<Func<TEntity, object>> sortBy = null,
        bool ascending = true,
        CancellationToken cancellationToken = default)
        => Disk.GetPageAsync(pageSize, position, predicate, sortBy, ascending, cancellationToken);

    public override Task<Paging.CursorPage<T>> GetPageProjectionAsync<T>(
        int pageSize,
        Paging.PagePosition position,
        Expression<Func<TEntity, T>> projection,
        Expression<Func<TEntity, bool>> predicate = null,
        Expression<Func<TEntity, object>> sortBy = null,
        bool ascending = true,
        CancellationToken cancellationToken = default)
        => Disk.GetPageProjectionAsync(pageSize, position, projection, predicate, sortBy, ascending, cancellationToken);

    //Create
    public override Task AddAsync(TEntity entity, IClientSessionHandle session = null, CancellationToken cancellationToken = default)
    {
        return Disk.AddAsync(entity, session, cancellationToken);
    }

    public override Task<bool> TryAddAsync(TEntity entity, IClientSessionHandle session = null, CancellationToken cancellationToken = default)
    {
        return Disk.TryAddAsync(entity, session, cancellationToken);
    }

    public override Task AddManyAsync(IEnumerable<TEntity> entities, IClientSessionHandle session = null, CancellationToken cancellationToken = default)
    {
        return Disk.AddManyAsync(entities, session, cancellationToken);
    }

    //Update
    public Task<long> UpdateUnlockedAsync(Expression<Func<TEntity, bool>> predicate, UpdateDefinition<TEntity> update)
    {
        var filter = Builders<TEntity>.Filter.Where(predicate);
        return UpdateUnlockedAsync(filter, update);
    }

    public async Task<long> UpdateUnlockedAsync(FilterDefinition<TEntity> filter, UpdateDefinition<TEntity> update)
    {
        var filters = new FilterDefinitionBuilder<TEntity>().And(UnlockedOrExpiredFilter, filter);
        return await Disk.UpdateManyAsync(filters, update);
    }

    //Delete
    public override async Task<TEntity> DeleteOneAsync(TKey id, IClientSessionHandle session = null, CancellationToken cancellationToken = default)
    {
        //Checked once, before the pick: cancelling between the pick and the commit would leave the document locked until it expires.
        cancellationToken.ThrowIfCancellationRequested();
        var scope = await PickForDeleteAsync(id, actor: nameof(DeleteOneAsync), session: session);
        if (scope == null) return null;

        var item = await scope.CommitAsync();
        return item;
    }

    public Task<TEntity> DeleteOneUnlockedAsync(Expression<Func<TEntity, bool>> predicate, OneOption<TEntity> options = null)
    {
        return Disk.DeleteOneAsync(UnlockedOrExpiredFilter.AndAlso(predicate), options);
    }

    public Task<TEntity> DeleteOneUnlockedAsync(FilterDefinition<TEntity> filter, OneOption<TEntity> options = null)
    {
        var unlockedOrExpired = Builders<TEntity>.Filter.Where(UnlockedOrExpiredFilter);

        if (filter == null) return Disk.DeleteOneAsync(unlockedOrExpired, options);

        var combined = Builders<TEntity>.Filter.And(unlockedOrExpired, filter);
        return Disk.DeleteOneAsync(combined, options);
    }

    public Task<long> DeleteManyUnlockedAsync(Expression<Func<TEntity, bool>> predicate)
    {
        return Disk.DeleteManyAsync(UnlockedOrExpiredFilter.AndAlso(predicate ?? (_ => true)));
    }

    public Task<long> DeleteManyUnlockedAsync(FilterDefinition<TEntity> filter)
    {
        var unlockedOrExpired = Builders<TEntity>.Filter.Where(UnlockedOrExpiredFilter);

        if (filter == null || filter == FilterDefinition<TEntity>.Empty) return Disk.DeleteManyAsync(unlockedOrExpired);

        var combined = Builders<TEntity>.Filter.And(unlockedOrExpired, filter);
        return Disk.DeleteManyAsync(combined);
    }

    public async Task<long> DeleteManyAsync(DeleteMode deleteMode, Expression<Func<TEntity, bool>> predicate = null)
    {
        switch (deleteMode)
        {
            case DeleteMode.Unlocked:
                return await Disk.DeleteManyAsync(UnlockedOrExpiredFilter.AndAlso(predicate ?? (_ => true)));
            case DeleteMode.ExceptionOnly:
                return await Disk.DeleteManyAsync(ExceptionFilter.AndAlso(predicate ?? (_ => true)));
            case DeleteMode.LockedOnly:
                return await Disk.DeleteManyAsync(LockedFilter.AndAlso(predicate ?? (_ => true)));
            case DeleteMode.Any:
                return await Disk.DeleteManyAsync(predicate ?? (_ => true));
            default:
                throw new ArgumentOutOfRangeException(nameof(deleteMode), deleteMode, null);
        }
    }

    //Other
    public override Task DropCollectionAsync()
    {
        return Disk.DropCollectionAsync();
    }

    public override Task<bool> DropIfEmptyAsync()
    {
        return Disk.DropIfEmptyAsync();
    }

    public override Task<T> ExecuteAsync<T>(Func<IMongoCollection<TEntity>, Task<T>> execute, Operation operation)
    {
        if (operation != Operation.Read && operation != Operation.Create) throw new InvalidOperationException($"Only operations {nameof(Operation.Read)} and {nameof(Operation.Create)} are allowed for lockable repository collections. {nameof(Operation.Update)} and {nameof(Operation.Delete)} must go through the lock-acquire/commit cycle.");
        return Disk.ExecuteAsync(execute, operation);
    }

    public override Task<T> ExecuteAsync<T>(Func<IMongoCollection<TEntity>, CancellationToken, Task<T>> execute, Operation operation, CancellationToken cancellationToken)
    {
        if (operation != Operation.Read && operation != Operation.Create) throw new InvalidOperationException($"Only operations {nameof(Operation.Read)} and {nameof(Operation.Create)} are allowed for lockable repository collections. {nameof(Operation.Update)} and {nameof(Operation.Delete)} must go through the lock-acquire/commit cycle.");
        return Disk.ExecuteAsync(execute, operation, cancellationToken);
    }

    public override IAsyncEnumerable<T> ExecuteManyAsync<T>(Func<IMongoCollection<TEntity>, CancellationToken, Task<IAsyncCursor<T>>> queryFactory, CancellationToken cancellationToken = default)
    {
        return Disk.ExecuteManyAsync(queryFactory, cancellationToken);
    }

    public override IAsyncEnumerable<TEntity> GetDirtyAsync()
    {
        return Disk.GetDirtyAsync();
    }

    public override IReadOnlyList<IndexFailure> GetFailedIndices()
    {
        return Disk.GetFailedIndices();
    }

    internal override Task<StepResponse<IMongoCollection<TEntity>>> FetchCollectionAsync(bool initiate = true)
    {
        return Disk.FetchCollectionAsync(initiate);
    }

    internal override Task<bool> AssureIndex(IMongoCollection<TEntity> collection, bool forceAssure = false, bool throwOnException = false)
    {
        return Disk.AssureIndex(collection, forceAssure, throwOnException);
    }

    internal override Task<bool> AssureMissingUniqueIndexAsync()
    {
        return Disk.AssureMissingUniqueIndexAsync();
    }

    internal override Task<(int Before, int After)> DropIndex(IMongoCollection<TEntity> collection)
    {
        return Disk.DropIndex(collection);
    }

    internal override Task CleanAsync(IMongoCollection<TEntity> collection)
    {
        return Disk.CleanAsync(collection);
    }

    internal override Task<CleanInfo> CleanCollectionAsync(IMongoCollection<TEntity> collection, bool cleanGuids)
    {
        return Disk.CleanCollectionAsync(collection, cleanGuids);
    }

    internal override Task<CleanInfo> GetCleanInfoAsync()
    {
        return Disk.GetCleanInfoAsync();
    }

    //Lock
    public Expression<Func<TEntity, bool>> UnlockedOrExpiredFilter
    {
        get
        {
            var now = DateTime.UtcNow;
            Expression<Func<TEntity, bool>> expression = x =>
                x.Lock == null
                || (x.Lock.ExceptionInfo == null && x.Lock.ExpireTime < now);

            return expression;
        }
    }

    public Expression<Func<TEntity, bool>> LockedOrExceptionFilter
    {
        get
        {
            var now = DateTime.UtcNow;
            Expression<Func<TEntity, bool>> expression = x =>
                x.Lock != null
                && (x.Lock.ExceptionInfo != null || x.Lock.ExpireTime >= now);

            return expression;
        }
    }

    public Expression<Func<TEntity, bool>> ExceptionFilter
    {
        get
        {
            Expression<Func<TEntity, bool>> expression = x =>
                x.Lock != null
                && x.Lock.ExceptionInfo != null;

            return expression;
        }
    }

    public Expression<Func<TEntity, bool>> LockedFilter
    {
        get
        {
            var now = DateTime.UtcNow;
            Expression<Func<TEntity, bool>> expression = x =>
                x.Lock != null
                && x.Lock.ExpireTime >= now;

            return expression;
        }
    }

    // Returns the inner stream directly rather than re-yielding through an iterator: as an iterator
    // this method deferred the Disk.GetAsync call until the caller enumerated, which would have
    // deferred interception with it. Pure pass-through, so there is nothing to wrap.
    public IAsyncEnumerable<TEntity> GetUnlockedAsync(Expression<Func<TEntity, bool>> predicate = null, Options<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        return Disk.GetAsync(UnlockedOrExpiredFilter.AndAlso(predicate ?? (x => true)), options, cancellationToken);
    }

    public IAsyncEnumerable<TEntity> GetUnlockedAsync(FilterDefinition<TEntity> filter, Options<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        var baseFilter = Builders<TEntity>.Filter.Where(UnlockedOrExpiredFilter);
        var combinedFilter = Builders<TEntity>.Filter.And(baseFilter, filter);

        return Disk.GetAsync(combinedFilter, options, cancellationToken);
    }

    public async Task<EntityScope<TEntity, TKey>> PickForUpdateAsync(TKey id, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null)
    {
        var result = await CreateLockAsync(Builders<TEntity>.Filter.Eq(x => x.Id, id), null, timeout, actor, CommitMode.Update, completeAction, true, session);
        ThrowException(result);
        return result.EntityScope;
    }

    public async Task<EntityScope<TEntity, TKey>> PickForUpdateAsync(FilterDefinition<TEntity> filter, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null)
    {
        return await PickForUpdateAsync(filter, null, timeout, actor, completeAction, session);
    }

    public async Task<EntityScope<TEntity, TKey>> PickForUpdateAsync(FilterDefinition<TEntity> filter, PickOptions<TEntity> pickOptions, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null)
    {
        var result = await CreateLockAsync(filter, pickOptions, timeout, actor, CommitMode.Update, completeAction, false, session);
        ThrowException(result);
        return result.EntityScope;
    }

    public async Task<EntityScope<TEntity, TKey>> PickForUpdateAsync(Expression<Func<TEntity, bool>> predicate = null, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null)
    {
        return await PickForUpdateAsync(predicate, null, timeout, actor, completeAction, session);
    }

    public async Task<EntityScope<TEntity, TKey>> PickForUpdateAsync(Expression<Func<TEntity, bool>> predicate, PickOptions<TEntity> pickOptions, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null)
    {
        var result = await CreateLockAsync(predicate ?? (x => true), pickOptions, timeout, actor, CommitMode.Update, completeAction, false, session);
        ThrowException(result);
        return result.EntityScope;
    }

    public async Task<EntityScope<TEntity, TKey>> PickForDeleteAsync(TKey id, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null)
    {
        var result = await CreateLockAsync(Builders<TEntity>.Filter.Eq(x => x.Id, id), null, timeout, actor, CommitMode.Delete, completeAction, true, session);
        ThrowException(result);
        return result.EntityScope;
    }

    public async Task<EntityScope<TEntity, TKey>> PickForDeleteAsync(FilterDefinition<TEntity> filter, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null)
    {
        return await PickForDeleteAsync(filter, null, timeout, actor, completeAction, session);
    }

    public async Task<EntityScope<TEntity, TKey>> PickForDeleteAsync(FilterDefinition<TEntity> filter, PickOptions<TEntity> pickOptions, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null)
    {
        var result = await CreateLockAsync(filter, pickOptions, timeout, actor, CommitMode.Delete, completeAction, false, session);
        ThrowException(result);
        return result.EntityScope;
    }

    public async Task<EntityScope<TEntity, TKey>> PickForDeleteAsync(Expression<Func<TEntity, bool>> predicate = null, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null)
    {
        return await PickForDeleteAsync(predicate, null, timeout, actor, completeAction, session);
    }

    public async Task<EntityScope<TEntity, TKey>> PickForDeleteAsync(Expression<Func<TEntity, bool>> predicate, PickOptions<TEntity> pickOptions, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null)
    {
        var result = await CreateLockAsync(predicate ?? (x => true), pickOptions, timeout, actor, CommitMode.Delete, completeAction, false, session);
        ThrowException(result);
        return result.EntityScope;
    }

    public async Task<EntityScope<TEntity, TKey>> WaitForUpdateAsync(TKey id, TimeSpan? lockTimeout = null, TimeSpan? waitTimeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = default, CancellationToken cancellationToken = default)
    {
        return await WaitForLockAsync(Builders<TEntity>.Filter.Eq(x => x.Id, id), null, false, lockTimeout, waitTimeout, actor, cancellationToken, CommitMode.Update, completeAction);
    }

    public async Task<EntityScope<TEntity, TKey>> WaitForDeleteAsync(TKey id, TimeSpan? lockTimeout = null, TimeSpan? waitTimeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, CancellationToken cancellationToken = default)
    {
        return await WaitForLockAsync(Builders<TEntity>.Filter.Eq(x => x.Id, id), null, false, lockTimeout, waitTimeout, actor, cancellationToken, CommitMode.Delete, completeAction);
    }

    public async Task<EntityScope<TEntity, TKey>> WaitForUpdateAsync(PickOptions<TEntity> pickOptions, TimeSpan? lockTimeout = null, TimeSpan? waitTimeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, CancellationToken cancellationToken = default)
    {
        return await WaitForLockAsync(FilterDefinition<TEntity>.Empty, pickOptions, true, lockTimeout, waitTimeout, actor, cancellationToken, CommitMode.Update, completeAction);
    }

    public async Task<EntityScope<TEntity, TKey>> WaitForDeleteAsync(PickOptions<TEntity> pickOptions, TimeSpan? lockTimeout = null, TimeSpan? waitTimeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, CancellationToken cancellationToken = default)
    {
        return await WaitForLockAsync(FilterDefinition<TEntity>.Empty, pickOptions, true, lockTimeout, waitTimeout, actor, cancellationToken, CommitMode.Delete, completeAction);
    }

    public async Task<LockScope<TEntity, TKey>> LockAsync(TKey id, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null)
    {
        var result = await AcquireLockAsync(Builders<TEntity>.Filter.Eq(x => x.Id, id), null, timeout, actor, failIfLocked: true, session: session);
        ThrowException(result.ErrorInfo);
        return BuildLockScope(result.Entity, result.EntityLock, completeAction, session);
    }

    public async Task<LockScope<TEntity, TKey>> LockAsync(FilterDefinition<TEntity> filter, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null)
    {
        return await LockAsync(filter, null, timeout, actor, completeAction, session);
    }

    public async Task<LockScope<TEntity, TKey>> LockAsync(FilterDefinition<TEntity> filter, PickOptions<TEntity> pickOptions, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null)
    {
        var result = await AcquireLockAsync(filter, pickOptions, timeout, actor, failIfLocked: false, session: session);
        ThrowException(result.ErrorInfo);
        return BuildLockScope(result.Entity, result.EntityLock, completeAction, session);
    }

    public async Task<LockScope<TEntity, TKey>> LockAsync(Expression<Func<TEntity, bool>> predicate = null, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null)
    {
        return await LockAsync(predicate, null, timeout, actor, completeAction, session);
    }

    public async Task<LockScope<TEntity, TKey>> LockAsync(Expression<Func<TEntity, bool>> predicate, PickOptions<TEntity> pickOptions, TimeSpan? timeout = null, string actor = null, Func<CallbackResult<TEntity>, Task> completeAction = null, IClientSessionHandle session = null)
    {
        var result = await AcquireLockAsync(predicate ?? (x => true), pickOptions, timeout, actor, failIfLocked: false, session: session);
        ThrowException(result.ErrorInfo);
        return BuildLockScope(result.Entity, result.EntityLock, completeAction, session);
    }

    public async Task<DocumentLease<TEntity, TKey>> LockManyAsync(IEnumerable<TKey> ids, TimeSpan? timeout = null, string actor = null, CancellationToken cancellationToken = default, IClientSessionHandle session = null)
    {
        if (ids == null) throw new ArgumentNullException(nameof(ids));

        var sortedIds = ids.Distinct().OrderBy(id => id, Comparer<TKey>.Default).ToList();

        if (sortedIds.Count == 0)
        {
            return new DocumentLease<TEntity, TKey>(Array.Empty<DocumentLeaseEntry<TEntity, TKey>>(), session, this);
        }

        var entries = new List<DocumentLeaseEntry<TEntity, TKey>>();
        try
        {
            foreach (var id in sortedIds)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var result = await AcquireLockAsync(Builders<TEntity>.Filter.Eq(x => x.Id, id), null, timeout, actor, failIfLocked: true, session: session);
                ThrowException(result.ErrorInfo);

                if (result.Entity == null)
                {
                    throw new InvalidOperationException($"No document with id '{id}' was found.");
                }

                var entityLock = result.EntityLock;
                Func<TEntity, CommitMode?, Exception, IClientSessionHandle, Task> releaseAction = (e, mode, exception, sess) =>
                {
                    switch (mode)
                    {
                        case CommitMode.Update:
                            return ReleaseAsync(e, entityLock, commit: true, exception, completeAction: null, PrepareCommitForUpdateAsync, sess);
                        case CommitMode.Delete:
                            return ReleaseAsync(e, entityLock, commit: true, exception, completeAction: null, PerformCommitForDeleteAsync, sess);
                        case null:
                            return ReleaseAsync(e, entityLock, commit: false, exception, completeAction: null, null, sess);
                        default:
                            throw new ArgumentOutOfRangeException(nameof(mode), mode, null);
                    }
                };

                entries.Add(new DocumentLeaseEntry<TEntity, TKey>(result.Entity, releaseAction));
                _releaseEvent.Set();
            }

            return new DocumentLease<TEntity, TKey>(entries, session, this);
        }
        catch
        {
            await ReleaseAcquiredAsync(entries, session);
            throw;
        }
    }

    public async Task<DocumentLease<TEntity, TKey>> LockManyAsync(FilterDefinition<TEntity> filter, TimeSpan? timeout = null, string actor = null, CancellationToken cancellationToken = default, IClientSessionHandle session = null)
    {
        if (filter == null) throw new ArgumentNullException(nameof(filter));

        var ids = await GetAsync(filter).Select(e => e.Id).ToArrayAsync(cancellationToken);
        return await LockManyAsync(ids, timeout, actor, cancellationToken, session);
    }

    public Task<DocumentLease<TEntity, TKey>> LockManyAsync(Expression<Func<TEntity, bool>> predicate, TimeSpan? timeout = null, string actor = null, CancellationToken cancellationToken = default, IClientSessionHandle session = null)
    {
        if (predicate == null) throw new ArgumentNullException(nameof(predicate));

        return LockManyAsync(Builders<TEntity>.Filter.Where(predicate), timeout, actor, cancellationToken, session);
    }

    async Task IDocumentLeaseTransactionRunner.RunInTransactionAsync(Func<IClientSessionHandle, CancellationToken, Task> body, CancellationToken cancellationToken)
    {
        //NOTE: The session comes from this collection's own service; resolving it from the configuration name alone drops DatabasePart and lands the transaction on another database, or none when the connection string templates {part}.
        using var session = await _mongoDbService.StartSessionAsync(cancellationToken: cancellationToken);
        await session.WithTransactionAsync(async (s, ct) =>
        {
            await body(s, ct);
            return true;
        }, cancellationToken: cancellationToken);
    }

    private static async Task ReleaseAcquiredAsync(IEnumerable<DocumentLeaseEntry<TEntity, TKey>> entries, IClientSessionHandle session = null)
    {
        foreach (var entry in entries)
        {
            try
            {
                await entry.ReleaseAction.Invoke(entry.Entity, null, null, session);
            }
            catch
            {
                // Best-effort rollback — swallow to avoid hiding the original failure.
            }
        }
    }

    private LockScope<TEntity, TKey> BuildLockScope(TEntity entity, Lock entityLock, Func<CallbackResult<TEntity>, Task> completeAction, IClientSessionHandle session = null)
    {
        if (entity == null) return null;

        var lockHandle = new LockHandle(entityLock);
        Func<TEntity, CommitMode?, Exception, Task> releaseAction = (e, mode, exception) =>
        {
            switch (mode)
            {
                case CommitMode.Update:
                    return ReleaseAsync(e, lockHandle.Current, commit: true, exception, completeAction, PrepareCommitForUpdateAsync, session);
                case CommitMode.Delete:
                    return ReleaseAsync(e, lockHandle.Current, commit: true, exception, completeAction, PerformCommitForDeleteAsync, session);
                case null:
                    return ReleaseAsync(e, lockHandle.Current, commit: false, exception, completeAction, null, session);
                default:
                    throw new ArgumentOutOfRangeException(nameof(mode), mode, null);
            }
        };

        Func<TimeSpan, bool, Task<LockExtensionResult>> extendAction = (extension, force) => ExtendLockCoreAsync(entity, lockHandle, extension, force, session);

        _releaseEvent.Set();
        return new LockScope<TEntity, TKey>(entity, releaseAction, extendAction);
    }

    /// <summary>
    /// Guarded, write-throttled lock-extension primitive. When a write happens it atomically pushes the
    /// <see cref="Lock.ExpireTime"/> of the document matching <paramref name="lockHandle"/>'s
    /// <see cref="Lock.LockKey"/> to <c>UtcNow + <paramref name="extension"/></c> and records the write time,
    /// updating <paramref name="lockHandle"/> in place so the holding scope's release/commit path sees the
    /// refreshed expiry. Calls within <see cref="MinLockExtendInterval"/> of the previous write are in-memory
    /// no-ops (unless <paramref name="force"/>). The <c>LockKey</c> match mirrors
    /// <see cref="PrepareCommitForUpdateAsync"/> and carries the safety guarantee; an expired lock can still be
    /// extended when no other writer has taken it, gated by <see cref="AllowDelayedCommit"/>. Throws
    /// <see cref="LockExpiredException"/> when the lock is expired under strict TTL, or is no longer held by this
    /// key (re-acquired, released, or the document was removed).
    /// </summary>
    private async Task<LockExtensionResult> ExtendLockCoreAsync(TEntity entity, LockHandle lockHandle, TimeSpan extension, bool force, IClientSessionHandle session)
    {
        var now = DateTime.UtcNow;
        var current = lockHandle.Current;

        // Write-throttle: at most one DB write per MinLockExtendInterval (unless forced). Calls inside the
        // window are in-memory no-ops, so a tight or irregular loop that extends frequently does not hammer the DB.
        if (!force && now - lockHandle.LastWriteAt < MinLockExtendInterval)
        {
            return new LockExtensionResult { ExpireTime = current.ExpireTime, Extended = false };
        }

        // Strict-TTL gate (mirrors commit): refuse to extend a lock already past expiry unless delayed
        // operations are allowed. The LockKey match below still carries the safety guarantee.
        var expired = now > current.ExpireTime;
        if (expired && !AllowDelayedCommit)
        {
            throw new LockExpiredException($"Too late to extend the lock on entity of type {typeof(TEntity).Name} with id '{entity.Id}' — it expired and the collection is in strict-TTL mode.", current.ExpireTime - current.LockTime, now - current.LockTime);
        }

        var newLock = current with { ExpireTime = now.Add(extension) };

        //NOTE: This filter assures that the correct lock still exists on the entity (mirrors PrepareCommitForUpdateAsync).
        var filter = Builders<TEntity>.Filter.And(
            Builders<TEntity>.Filter.Eq(x => x.Id, entity.Id),
            Builders<TEntity>.Filter.Ne(x => x.Lock, null),
            Builders<TEntity>.Filter.Eq(x => x.Lock.LockKey, current.LockKey)
        );
        var update = new UpdateDefinitionBuilder<TEntity>().Set(x => x.Lock, newLock);
        var result = await Disk.UpdateOneAsync(filter, update, OneOption<TEntity>.FirstOrDefault, session); //Use FirstOrDefault since it is atomic safe.

        if (result.Before == null)
        {
            throw new LockExpiredException($"Cannot extend the lock on entity of type {typeof(TEntity).Name} with id '{entity.Id}' — it is no longer held by this lock (expired and re-acquired, released, or the document was removed).", current.ExpireTime - current.LockTime, now - current.LockTime);
        }

        lockHandle.Current = newLock;
        lockHandle.LastWriteAt = now;
        return new LockExtensionResult { ExpireTime = newLock.ExpireTime, Extended = true };
    }

    public IAsyncEnumerable<EntityLock<TEntity, TKey>> GetWithLockInfoAsync(FilterDefinition<TEntity> filter = null, Options<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        return Disk.GetAsync(filter, options, cancellationToken)
            .Select(x => new EntityLock<TEntity, TKey>(x, x.Lock));
    }

    public IAsyncEnumerable<EntityLock<TEntity, TKey>> GetLockedAsync(LockMode lockMode, FilterDefinition<TEntity> filter = null, Options<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;

        var builder = Builders<TEntity>.Filter;
        var filters = new List<FilterDefinition<TEntity>>
        {
            new FilterDefinitionBuilder<TEntity>().Ne(x => x.Lock, null)
        };
        if (filter != null) filters.Add(filter);

        if (lockMode.HasFlag(LockMode.Locked) && lockMode.HasFlag(LockMode.Exception))
        {
            filters.Add(
                Builders<TEntity>.Filter.Or(
                    new FilterDefinitionBuilder<TEntity>().Ne(x => x.Lock.ExceptionInfo, null),
                    Builders<TEntity>.Filter.And(
                        new FilterDefinitionBuilder<TEntity>().Eq(x => x.Lock.ExceptionInfo, null),
                        new FilterDefinitionBuilder<TEntity>().Gte(x => x.Lock.ExpireTime, now)
                    )
                )
            );
        }
        else if (lockMode.HasFlag(LockMode.Locked))
        {
            filters.Add(new FilterDefinitionBuilder<TEntity>().Eq(x => x.Lock.ExceptionInfo, null));
            filters.Add(new FilterDefinitionBuilder<TEntity>().Gte(x => x.Lock.ExpireTime, now));
        }
        else if (lockMode.HasFlag(LockMode.Exception))
        {
            filters.Add(new FilterDefinitionBuilder<TEntity>().Ne(x => x.Lock.ExceptionInfo, null));
        }

        return Disk.GetAsync(builder.And(filters), options, cancellationToken)
            .Select(x => new EntityLock<TEntity, TKey>(x, x.Lock));
    }

    public IAsyncEnumerable<EntityLock<TEntity, TKey>> GetExpiredAsync(FilterDefinition<TEntity> filter = null, Options<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;

        var builder = Builders<TEntity>.Filter;
        var filters = new List<FilterDefinition<TEntity>>
        {
            new FilterDefinitionBuilder<TEntity>().Ne(x => x.Lock, null),
            new FilterDefinitionBuilder<TEntity>().Eq(x => x.Lock.ExceptionInfo, null),
            new FilterDefinitionBuilder<TEntity>().Lt(x => x.Lock.ExpireTime, now)
        };

        if (filter != null) filters.Add(filter);

        return Disk.GetAsync(builder.And(filters), options, cancellationToken)
            .Select(x => new EntityLock<TEntity, TKey>(x, x.Lock));
    }

    public async Task<EntityChangeResult<TEntity>> ReleaseOneAsync(TKey id, ReleaseMode mode)
    {
        var filter = Builders<TEntity>.Filter.And(Builders<TEntity>.Filter.Eq(x => x.Id, id), BuildReleaseFilter(mode));
        var update = new UpdateDefinitionBuilder<TEntity>().Set(x => x.Lock, null);
        var result = await Disk.UpdateOneAsync(filter, update, OneOption<TEntity>.FirstOrDefault); //Use FirstOrDefault since it is atomic safe.
        return result;
    }

    public async Task<long> ReleaseManyAsync(ReleaseMode mode)
    {
        var filter = BuildReleaseFilter(mode);
        var update = new UpdateDefinitionBuilder<TEntity>().Set(x => x.Lock, null);
        var result = await Disk.UpdateManyAsync(filter, update);
        return result;
    }

    private static FilterDefinition<TEntity> BuildReleaseFilter(ReleaseMode mode)
    {
        FilterDefinition<TEntity> filter;
        switch (mode)
        {
            case ReleaseMode.ExceptionOnly:
                filter = Builders<TEntity>.Filter.And(
                    Builders<TEntity>.Filter.Ne(x => x.Lock, null),
                    Builders<TEntity>.Filter.Ne(x => x.Lock.ExceptionInfo, null)
                );
                break;
            case ReleaseMode.LockedOnly:
                filter = Builders<TEntity>.Filter.And(
                    Builders<TEntity>.Filter.Ne(x => x.Lock, null),
                    Builders<TEntity>.Filter.Eq(x => x.Lock.ExceptionInfo, null)
                );
                break;
            case ReleaseMode.Any:
                filter = Builders<TEntity>.Filter.And(
                    Builders<TEntity>.Filter.Ne(x => x.Lock, null)
                );
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mode), mode, null);
        }

        return filter;
    }

    /// <summary>
    /// How often a waiting call checks again when no release signal reaches it: a fifth of the wait, between 100 ms
    /// and 5 s, so short waits keep their cadence and long ones stay responsive. Override to tune.
    /// </summary>
    protected virtual TimeSpan GetWaitRecheckInterval(TimeSpan waitTimeout)
    {
        var interval = waitTimeout / 5;
        if (interval < MinWaitRecheckInterval) return MinWaitRecheckInterval;
        return interval > MaxWaitRecheckInterval ? MaxWaitRecheckInterval : interval;
    }

    // ReSharper disable StaticMemberInGenericType -- constants, the same for every entity type
    private static readonly TimeSpan MinWaitRecheckInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan MaxWaitRecheckInterval = TimeSpan.FromSeconds(5);
    // ReSharper restore StaticMemberInGenericType

    /// <summary>
    /// The loop behind every <c>WaitFor*</c>. <paramref name="sorted"/> false: one document by id, which stops once its
    /// state is final (locked by us, missing, or with an exception attached). True: the whole collection in
    /// <paramref name="pickOptions"/> order, which goes on until a document is locked, an empty collection included.
    /// </summary>
    private async Task<EntityScope<TEntity, TKey>> WaitForLockAsync(FilterDefinition<TEntity> filter, PickOptions<TEntity> pickOptions, bool sorted, TimeSpan? lockTimeout, TimeSpan? waitTimeout, string actor, CancellationToken cancellationToken, CommitMode commitMode, Func<CallbackResult<TEntity>, Task> completeAction)
    {
        //NOTE: waitTimeout bounds the wait and lockTimeout the lease. Before #224 the wait fell back to lockTimeout
        //      first, so a long lease stretched the wait and a short one cut it.
        var waitBudget = waitTimeout ?? DefaultTimeout;
        var lease = lockTimeout ?? DefaultTimeout;
        var recheckInterval = GetWaitRecheckInterval(waitBudget);
        using var timeoutCts = new CancellationTokenSource(waitBudget);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        //NOTE: The id path asks why a miss happened (failIfLocked), to stop on a final state. The sorted path does not:
        //      on the whole collection that would read every document on every poll, and for a queue a miss is the
        //      normal state, not a fault.
        var failIfLocked = !sorted;

        while (!linkedCts.Token.IsCancellationRequested)
        {
            var result = await CreateLockAsync(filter, pickOptions, lease, actor, commitMode, completeAction, failIfLocked);
            if (IsFinal(result)) return HandleFinalResult(result);

            //NOTE: Waits on the release signal without holding a thread; the recheck covers a missed signal.
            await _releaseEvent.WaitOneAsync(recheckInterval, linkedCts.Token);
        }

        if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException("The operation was canceled.");

        var finalCheckResult = await CreateLockAsync(filter, pickOptions, lease, actor, commitMode, completeAction, failIfLocked);
        if (IsFinal(finalCheckResult)) return HandleFinalResult(finalCheckResult);

        throw new TimeoutException(sorted
            ? $"No document could be locked for {commitMode.ToString().ToLowerInvariant()} within {waitBudget}."
            : "No valid entity has been released for update.");

        bool IsFinal((EntityScope<TEntity, TKey> EntityScope, ErrorInfo errorInfo, bool ShouldWait) result)
        {
            return sorted ? result.EntityScope != null : !result.ShouldWait;
        }

        EntityScope<TEntity, TKey> HandleFinalResult((EntityScope<TEntity, TKey> EntityScope, ErrorInfo errorInfo, bool ShouldWait) result)
        {
            ThrowException(result);
            return result.EntityScope;
        }
    }

    /// <summary>
    /// Pure lock-acquisition primitive. Atomically attempts to set the <see cref="LockableEntityBase{TKey}.Lock"/>
    /// field on a document matching <paramref name="filter"/>. Returns the locked entity + the lock details on success.
    /// On failure, returns either <c>(null, null, null, false)</c> when the filter matches no documents
    /// (and <paramref name="failIfLocked"/> is <c>false</c>), or <c>(null, null, errorInfo, shouldWait)</c> when the
    /// document exists but cannot be locked. Used by <see cref="CreateLockAsync"/> (legacy <c>Pick*</c> path)
    /// and by <c>LockAsync</c> (commit-mode-at-commit-time path).
    /// </summary>
    private async Task<(TEntity Entity, Lock EntityLock, ErrorInfo ErrorInfo, bool ShouldWait)> AcquireLockAsync(FilterDefinition<TEntity> filter, PickOptions<TEntity> pickOptions, TimeSpan? timeout, string actor, bool failIfLocked, IClientSessionHandle session = null)
    {
        var timeoutTotUse = timeout ?? DefaultTimeout;
        if (timeoutTotUse.Ticks < 0) throw new ArgumentException($"{nameof(timeout)} cannot be less than zero. Provided or default value is {timeoutTotUse}.");
        if (RequireActor && actor.IsNullOrEmpty()) throw new ArgumentNullException(nameof(actor), $"No {nameof(actor)} provided. Set {nameof(RequireActor)} to false or provide {nameof(actor)}.");

        var now = DateTime.UtcNow;
        var lockKey = Guid.NewGuid();
        actor = actor.NullIfEmpty();

        var unlockedFilter = Builders<TEntity>.Filter.And(
            filter,
            Builders<TEntity>.Filter.Eq(x => x.Lock, null)
        );
        var expiredLockFilter = Builders<TEntity>.Filter.And(
            filter,
            Builders<TEntity>.Filter.Ne(x => x.Lock, null),
            Builders<TEntity>.Filter.Eq(x => x.Lock.ExceptionInfo, null),
            Builders<TEntity>.Filter.Lt(x => x.Lock.ExpireTime, now)
        );
        var matchFilter = Builders<TEntity>.Filter.Or(unlockedFilter, expiredLockFilter);

        var entityLock = new Lock
        {
            LockKey = lockKey,
            LockTime = now,
            ExpireTime = now.Add(timeoutTotUse),
            Actor = actor,
            ExceptionInfo = null,
        };

        var update = new UpdateDefinitionBuilder<TEntity>().Set(x => x.Lock, entityLock);

        var pickOne = new OneOption<TEntity> { Mode = EMode.FirstOrDefault, Sort = pickOptions?.Sort }; //Mode stays FirstOrDefault since it is atomic safe.

        var result = await Disk.UpdateOneAsync(matchFilter, update, pickOne, session);
        if (result.Before == null) //Document is missing or is already locked
        {
            if (!failIfLocked) return (null, null, null, false); //No document matches the filter.

            var docs = await GetAsync(filter).ToArrayAsync();

            if (!docs.Any()) return (null, null, null, false); //No document matches the filter.

            if (docs.Length == 1)
            {
                var doc = docs.Single();
                if (doc.Lock?.ExceptionInfo == null)
                {
                    var timeString = doc.Lock == null ? null : $" for {doc.Lock.ExpireTime - now}";
                    var actorString = doc.Lock?.Actor == null ? null : $" by '{doc.Lock.Actor}'";

                    return (null, null, new ErrorInfo
                    {
                        Message = $"Entity with id '{doc.Id}' is locked{actorString}{timeString}.",
                        Type = ErrorInfoType.Locked
                    }, true);
                }

                if (doc.Lock.ExceptionInfo != null)
                {
                    return (null, null, new ErrorInfo
                    {
                        Message = $"Entity with id '{doc.Id}' has an exception attached.",
                        Type = ErrorInfoType.Error
                    }, false);
                }

                return (null, null, new ErrorInfo
                {
                    Message = $"Entity with id '{doc.Id}' has an unknown state.",
                    Type = ErrorInfoType.Unknown
                }, false);
            }

            return (null, null, new ErrorInfo
            {
                Message = $"Matched with {docs.Length} documents but no unlocked",
                Type = ErrorInfoType.Unknown
            }, false);
        }
        else
        {
            FireAndForgetEvent(() => Task.FromResult(result.Before), LockAction.Locked); //NOTE: using before here would be same as after, since we are not getting the lock information.
        }

        if (result.Before.Lock != null)
        {
            if (now <= result.Before.Lock.ExpireTime)
            {
                throw new NotSupportedException($"The entity that was picked had a lock that has not yet expired. [ExpireTime: {result.Before.Lock.ExpireTime}, LockTime: {result.Before.Lock.LockTime}, BeforeActor: {result.Before.Lock.Actor}, Actor: {actor}, Now: {now}]");
            }

            if (result.Before.Lock.ExceptionInfo != null)
            {
                throw new NotSupportedException($"The entity that was picked had an exception attached. [ExpireTime: {result.Before.Lock.ExpireTime}, LockTime: {result.Before.Lock.LockTime}, Exception: {result.Before.Lock.ExceptionInfo.Message}, BeforeActor: {result.Before.Lock.Actor}, Actor: {actor}, Now: {now}]");
            }

            _logger?.LogInformation("{Actor} picked an entity from {BeforeActor} that expired {Expired} ago.", actor, result.Before.Lock.Actor, result.Before.Lock.ExpireTime - now);
        }

        return (result.Before, entityLock, null, false);
    }

    /// <summary>
    /// Legacy <c>Pick*</c> entry point: acquires the lock via <see cref="AcquireLockAsync"/>, then constructs an
    /// <see cref="EntityScope{TEntity, TKey}"/> whose release action is bound to <paramref name="commitMode"/>.
    /// </summary>
    private async Task<(EntityScope<TEntity, TKey> EntityScope, ErrorInfo errorInfo, bool ShouldWait)> CreateLockAsync(FilterDefinition<TEntity> filter, PickOptions<TEntity> pickOptions, TimeSpan? timeout, string actor, CommitMode commitMode, Func<CallbackResult<TEntity>, Task> completeAction, bool failIfLocked, IClientSessionHandle session = null)
    {
        var (entity, entityLock, errorInfo, shouldWait) = await AcquireLockAsync(filter, pickOptions, timeout, actor, failIfLocked, session);
        if (entity == null) return (null, errorInfo, shouldWait);

        var lockHandle = new LockHandle(entityLock);
        Func<TEntity, bool, Exception, Task> releaseAction;
        try
        {
            switch (commitMode)
            {
                case CommitMode.Update:
                    releaseAction = (e, commit, exception) => ReleaseAsync(e, lockHandle.Current, commit, exception, completeAction, PrepareCommitForUpdateAsync, session);
                    break;
                case CommitMode.Delete:
                    releaseAction = (e, commit, exception) => ReleaseAsync(e, lockHandle.Current, commit, exception, completeAction, PerformCommitForDeleteAsync, session);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(commitMode), commitMode, null);
            }
        }
        finally
        {
            _releaseEvent.Set();
        }

        Func<TimeSpan, bool, Task<LockExtensionResult>> extendAction = (extension, force) => ExtendLockCoreAsync(entity, lockHandle, extension, force, session);
        return (new EntityScope<TEntity, TKey>(entity, releaseAction, extendAction), null, false);
    }

    private async Task<bool> ReleaseAsync(TEntity entity, Lock entityLock, bool commit, Exception exception, Func<CallbackResult<TEntity>, Task> completeAction, Func<TEntity, Lock, Func<CallbackResult<TEntity>, Task>, Lock, IClientSessionHandle, Task<(EntityChangeResult<TEntity>, LockAction)>> releaseAction, IClientSessionHandle session = null)
    {
        if (commit && exception != null) throw new ArgumentException("Cannot commit entity when there is an exception.");

        var lockTime = DateTime.UtcNow - entityLock.LockTime;
        var timeout = entityLock.ExpireTime - entityLock.LockTime;
        var lockInfo = BuildLockInfo(entityLock, exception);
        var expired = lockTime > timeout;
        // ReSharper disable once ConditionIsAlwaysTrueOrFalse -- the guard at the top already throws; kept so the condition reads on its own
        var delayedCommit = expired && commit && exception == null && AllowDelayedCommit;

        // Strict-TTL gate: throw on expired commit / expired exception-release unless this is
        // a delayed-commit path explicitly enabled by the AllowDelayedCommit option. The
        // exception-release branch always remains strict — a delayed exception-record on a
        // lock that may have been picked elsewhere has no clean semantics.
        if (expired && (exception != null || (commit && !AllowDelayedCommit)))
        {
            throw new LockExpiredException($"Too late to release entity of type {typeof(TEntity).Name} locked by {entityLock.Actor}.", timeout, lockTime);
        }

        if (delayedCommit)
        {
            _logger?.LogInformation(
                "Lockable entity {entityId} in collection {collection} committed {expiredBy} after lock expiry — no other writer had modified it.",
                entity.Id, ProtectedCollectionName, lockTime - timeout);
        }

        EntityChangeResult<TEntity> result;
        TEntity after = null;
        LockAction lockAction;
        if (commit)
        {
            var r = await releaseAction.Invoke(entity, entityLock, completeAction, lockInfo, session);
            result = r.Item1;
            lockAction = r.Item2;
            if (result == null) return true;
        }
        else
        {
            var update = new UpdateDefinitionBuilder<TEntity>()
                .Set(x => x.Lock, lockInfo);

            //NOTE: Conditional on our own lock key, as the commit paths are, so a release never touches a lock held by someone else.
            var ownLockFilter = Builders<TEntity>.Filter.And(
                Builders<TEntity>.Filter.Eq(x => x.Id, entity.Id),
                Builders<TEntity>.Filter.Ne(x => x.Lock, null),
                Builders<TEntity>.Filter.Eq(x => x.Lock.LockKey, entityLock.LockKey)
            );
            result = await Disk.UpdateOneAsync(ownLockFilter, update, OneOption<TEntity>.FirstOrDefault, session); //Use FirstOrDefault since it is atomic safe.

            if (result?.Before == null)
            {
                //NOTE: Gone, or locked by someone else: recording an exception says so, a plain release has nothing left to release.
                if (exception != null) throw new UnlockDifferentEntityException($"Cannot set error state on entity of type {typeof(TEntity).Name} with id '{entity.Id}', lock key mismatch - it no longer exists or is no longer locked by {entityLock.Actor}. [EntityLockTime: {entityLock.LockTime}, EntityExpireTime: {entityLock.ExpireTime}, Now: {DateTime.UtcNow}]");

                _logger?.LogDebug("Release of entity {entityId} of type {entityType} in collection {collection} skipped; it no longer exists or its lock is no longer held by {actor}.", entity.Id, typeof(TEntity).Name, ProtectedCollectionName, entityLock.Actor);
                return false;
            }

            lockAction = lockInfo?.ExceptionInfo != null ? LockAction.Exception : LockAction.Abandoned;

            if (LockEvent != null)
            {
                after = await result.GetAfterAsync();
                var afterCopy = after;
                FireAndForgetEvent(() => Task.FromResult(afterCopy), lockAction);
            }
        }

        if (result.Before == null) throw new InvalidOperationException("Cannot find entity before release.");
        if (result.Before.Lock == null) throw new InvalidOperationException("No lock information for document before release.");

        after ??= await result.GetAfterAsync();
        if (after == null && Debugger.IsAttached) throw new InvalidOperationException($"Entity {typeof(TEntity).Name} with id '{entity.Id}' does not exist after release.");

        // Fire the post-release callback when the lease produced a real write — either within
        // the TTL window, or via the new delayed-commit path (commit happened, no other writer
        // had touched the document). Skip when the lock was past expiry AND the consumer chose
        // not to commit (abandon-after-expiry).
        if (completeAction != null && (!expired || commit))
        {
            await completeAction.Invoke(new CallbackResult<TEntity> { LockAction = lockAction, Before = result.Before, After = after });
        }

        return after?.Lock == null;
    }

    private async Task<(EntityChangeResult<TEntity>, LockAction)> PrepareCommitForUpdateAsync(TEntity entity, Lock entityLock, Func<CallbackResult<TEntity>, Task> completeAction, Lock lockInfo, IClientSessionHandle session)
    {
        var updatedEntity = entity with
        {
            Lock = lockInfo
        };

        //NOTE: This filter assures that the correct lock still exists on the entity.
        var filter = Builders<TEntity>.Filter.And(
            Builders<TEntity>.Filter.Eq(x => x.Id, entity.Id),
            Builders<TEntity>.Filter.Ne(x => x.Lock, null),
            Builders<TEntity>.Filter.Eq(x => x.Lock.LockKey, entityLock.LockKey)
        );
        var result = await Disk.ReplaceOneAsync(updatedEntity, filter, OneOption<TEntity>.FirstOrDefault, session); //Use FirstOrDefault since it is atomic safe.

        FireAndForgetEvent(async () => await result.GetAfterAsync(), LockAction.CommitUpdated);

        return (result, LockAction.CommitUpdated);
    }

    private async Task<(EntityChangeResult<TEntity>, LockAction)> PerformCommitForDeleteAsync(TEntity entity, Lock entityLock, Func<CallbackResult<TEntity>, Task> completeAction, Lock lockInfo, IClientSessionHandle session)
    {
        var before = await Disk.DeleteOneAsync(x => x.Id.Equals(entity.Id) && x.Lock != null && x.Lock.LockKey == entityLock.LockKey, session: session);
        if (before == null)
        {
            var item = await Disk.GetOneAsync(entity.Id);
            if (item == null) throw new InvalidOperationException($"Entity of type {typeof(TEntity).Name} with id '{entity.Id}' was not deleted on commit, it did not exist. [EntityActor: {entity.Lock?.Actor}, EntityLockTime: {entity.Lock?.LockTime}, EntityExpireTime: {entity.Lock?.ExpireTime}, EntityException: {entity.Lock?.ExceptionInfo?.Message}, Now: {DateTime.UtcNow}]");
            throw new InvalidOperationException($"Entity of type {typeof(TEntity).Name} with id '{entity.Id}' was not deleted on commit, lock key mismatch. [EntityActor: {entity.Lock?.Actor}, EntityLockTime: {entity.Lock?.LockTime}, EntityExpireTime: {entity.Lock?.ExpireTime}, EntityException: {entity.Lock?.ExceptionInfo?.Message}, CurrentActor: {item.Lock?.Actor}, CurrentLockTime: {item.Lock?.LockTime}, CurrentExpireTime: {item.Lock?.ExpireTime}, CurrentException: {item.Lock?.ExceptionInfo?.Message}, Now: {DateTime.UtcNow}]");
        }

        FireAndForgetEvent(() => Task.FromResult(before), LockAction.CommitDeleted);

        if (completeAction != null)
        {
            await completeAction.Invoke(new CallbackResult<TEntity> { LockAction = LockAction.CommitDeleted, Before = before, After = null });
        }

        return (null, LockAction.CommitDeleted);
    }

    private void FireAndForgetEvent(Func<Task<TEntity>> entityLoader, LockAction lockAction)
    {
        if (LockEvent == null) return;

        Task.Run(async () =>
        {
            try
            {
                var entity = await entityLoader.Invoke();
                LockEvent?.Invoke(this, new LockEventArgs<TEntity>(entity, lockAction));
            }
            catch (Exception e)
            {
                _logger?.LogWarning(e, e.Message);
            }
        });
    }

    private Lock BuildLockInfo(Lock entityLock, Exception exception)
    {
        if (exception != null)
        {
            return (entityLock with
            {
                ExceptionInfo = new ExceptionInfo
                {
                    Type = exception.GetType().Name,
                    Message = exception.Message,
                    StackTrace = exception.StackTrace
                }
            });
        }

        return null;
    }

    private static void ThrowException((EntityScope<TEntity, TKey> EntityScope, ErrorInfo errorInfo, bool ShouldWait) result)
    {
        ThrowException(result.errorInfo);
    }

    private static void ThrowException(ErrorInfo errorInfo)
    {
        if (errorInfo != null)
        {
            switch (errorInfo.Type)
            {
                case ErrorInfoType.Locked:
                    throw new LockException(errorInfo.Message);
                case ErrorInfoType.Error:
                    throw new LockErrorException(errorInfo.Message);
                case ErrorInfoType.Unknown:
                    throw new UnknownException(errorInfo.Message);
                default:
                    throw new ArgumentOutOfRangeException(nameof(errorInfo.Type), $"Unknown type {nameof(errorInfo.Type)} {errorInfo.Type}");
            }
        }
    }

    /// <summary>
    /// Mutable holder for the active <see cref="Lock"/> of a single scope. Shared by the release and extend
    /// closures so extending the lock (<see cref="ExtendLockCoreAsync"/>) is visible to a later commit/release
    /// on the same scope. <see cref="LastWriteAt"/> drives the <see cref="MinLockExtendInterval"/> write-throttle
    /// and is seeded with the acquisition time so the lock is not re-written immediately after it is taken.
    /// </summary>
    private sealed class LockHandle
    {
        public Lock Current { get; set; }
        public DateTime LastWriteAt { get; set; }

        public LockHandle(Lock current)
        {
            Current = current;
            LastWriteAt = current.LockTime;
        }
    }
}

public class LockableRepositoryCollectionBase<TEntity> : LockableRepositoryCollectionBase<TEntity, ObjectId>
    where TEntity : LockableEntityBase
{
    protected LockableRepositoryCollectionBase(IMongoDbServiceFactory mongoDbServiceFactory, ILogger logger = null, DatabaseContext databaseContext = null)
        : base(mongoDbServiceFactory, logger, databaseContext)
    {
    }
}