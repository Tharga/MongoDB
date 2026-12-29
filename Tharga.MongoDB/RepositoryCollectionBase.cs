using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using Tharga.MongoDB.Configuration;
using Tharga.MongoDB.Disk;
using Tharga.MongoDB.Internals;

namespace Tharga.MongoDB;

public abstract class RepositoryCollectionBase
{
    public static event EventHandler<ActionEventArgs> ActionEvent;

    internal abstract string ServerName { get; }
    internal abstract string DatabaseName { get; }
    public abstract string CollectionName { get; }
    public abstract string ConfigurationName { get; }

    /// <summary>
    /// When the collection declares a unique index and does not exist yet, creates it with its declared indexes,
    /// so first writes cannot run before the unique index exists. Returns true when it did.
    /// </summary>
    internal abstract Task<bool> AssureMissingUniqueIndexAsync();

    internal void InvokeAction(ActionEventArgs.ActionData actionData, ActionEventArgs.ContextData contextData)
    {
        ActionEvent?.Invoke(this, new ActionEventArgs(actionData, contextData));
    }
}

public abstract class RepositoryCollectionBase<TEntity, TKey> : RepositoryCollectionBase, IRepositoryCollection<TEntity, TKey>
    where TEntity : EntityBase<TKey>
{
    protected readonly IMongoDbServiceFactory _mongoDbServiceFactory;
    protected readonly ILogger _logger;
    protected readonly DatabaseContext _databaseContext;
    protected readonly IMongoDbService _mongoDbService;
    private readonly Lazy<ActionEventArgs.ContextData> _contextData;

    protected RepositoryCollectionBase(IMongoDbServiceFactory mongoDbServiceFactory, ILogger logger, DatabaseContext databaseContext = null)
    {
        _mongoDbServiceFactory = mongoDbServiceFactory;
        _logger = logger;
        _databaseContext = databaseContext;

        _mongoDbService = mongoDbServiceFactory.GetMongoDbService(() => _databaseContext ?? new DatabaseContext { CollectionName = CollectionName, DatabasePart = DatabasePart, ConfigurationName = ConfigurationName });
        _contextData = new Lazy<ActionEventArgs.ContextData>(BuildContextData);
    }

    internal virtual IRepositoryCollection<TEntity, TKey> BaseCollection => this;
    private string DefaultCollectionName => typeof(TEntity).Name;
    protected string ProtectedCollectionName => CollectionName.ProtectCollectionName();
    internal override string ServerName => (_mongoDbService as IMongoDbServiceInternal)?.ServerName ?? _mongoDbService.GetDatabaseHostName();
    internal override string DatabaseName => _mongoDbService.GetDatabaseName();
    public override string CollectionName => _databaseContext?.CollectionName ?? DefaultCollectionName;
    public virtual string DatabasePart => _databaseContext?.DatabasePart;
    public override string ConfigurationName => _databaseContext?.ConfigurationName;
    public virtual bool AutoClean => _mongoDbService.GetAutoClean();
    public virtual bool CleanOnStartup => _mongoDbService.GetCleanOnStartup();
    public virtual CreateStrategy CreateCollectionStrategy => _mongoDbService.CreateCollectionStrategy();
    public virtual int? FetchSize => _mongoDbService.GetFetchSize();
    public virtual IEnumerable<CreateIndexModel<TEntity>> Indices => null;
    public virtual IEnumerable<CreateIndexModel<TEntity>> CoreIndices => null;
    public virtual IEnumerable<Type> Types => null;

    /// <summary>
    /// The level at which the collection logs an exception thrown by a database operation. The log entry is
    /// written before the exception reaches the caller, so override this to lower the level of exceptions the
    /// caller expects and handles, such as a duplicate-key error from a unique index used to detect a lost race.
    /// Return <see cref="LogLevel.None"/> to skip the entry. The exception is still thrown, and the call is
    /// still recorded by the monitor.
    /// </summary>
    /// <param name="exception">The exception the operation threw.</param>
    /// <param name="operation">The repository operation that threw, for example <c>AddAsync</c>.</param>
    /// <returns>
    /// By default <see cref="LogLevel.Warning"/> for connection, timeout and paused connection-pool errors,
    /// and <see cref="LogLevel.Error"/> for everything else.
    /// </returns>
    protected virtual LogLevel GetExceptionLogLevel(Exception exception, string operation)
    {
        return exception is MongoConnectionException or TimeoutException or MongoConnectionPoolPausedException
            ? LogLevel.Warning
            : LogLevel.Error;
    }

    internal LogLevel ResolveExceptionLogLevel(Exception exception, string operation) => GetExceptionLogLevel(exception, operation);

    //Read
    public abstract IAsyncEnumerable<TEntity> GetAsync(Expression<Func<TEntity, bool>> predicate = null, Options<TEntity> options = null, CancellationToken cancellationToken = default);
    public abstract IAsyncEnumerable<TEntity> GetAsync(FilterDefinition<TEntity> filter, Options<TEntity> options = null, CancellationToken cancellationToken = default);

    public abstract IAsyncEnumerable<T> GetProjectionAsync<T>(Expression<Func<TEntity, bool>> predicate = null, Options<TEntity> options = null, CancellationToken cancellationToken = default);
    public abstract IAsyncEnumerable<T> GetProjectionAsync<T>(FilterDefinition<TEntity> filter, Options<TEntity> options = null, CancellationToken cancellationToken = default);

    public abstract Task<Result<TEntity, TKey>> GetManyAsync(Expression<Func<TEntity, bool>> predicate = null, Options<TEntity> options = null, CancellationToken cancellationToken = default);
    public abstract Task<Result<TEntity, TKey>> GetManyAsync(FilterDefinition<TEntity> filter, Options<TEntity> options = null, CancellationToken cancellationToken = default);

    public abstract Task<Result<T>> GetManyProjectionAsync<T>(Expression<Func<TEntity, bool>> predicate = null, Options<TEntity> options = null, CancellationToken cancellationToken = default);
    public abstract Task<Result<T>> GetManyProjectionAsync<T>(FilterDefinition<TEntity> filter, Options<TEntity> options = null, CancellationToken cancellationToken = default);

    public abstract Task<TEntity> GetOneAsync(TKey id, CancellationToken cancellationToken = default);
    public abstract Task<TEntity> GetOneAsync(Expression<Func<TEntity, bool>> predicate, OneOption<TEntity> options = null, CancellationToken cancellationToken = default);
    public abstract Task<TEntity> GetOneAsync(FilterDefinition<TEntity> filter, OneOption<TEntity> options = null, CancellationToken cancellationToken = default);

    public abstract Task<long> CountAsync(Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default);
    public abstract Task<long> CountAsync(FilterDefinition<TEntity> filter, CancellationToken cancellationToken = default);
    public abstract Task<long> EstimatedCountAsync(CancellationToken cancellationToken = default);

    public abstract IAsyncEnumerable<TDerived> GetAsync<TDerived>(Expression<Func<TDerived, bool>> predicate = null, Options<TDerived> options = null, CancellationToken cancellationToken = default) where TDerived : TEntity;
    public abstract IAsyncEnumerable<TDerived> GetAsync<TDerived>(FilterDefinition<TDerived> filter, Options<TDerived> options = null, CancellationToken cancellationToken = default) where TDerived : TEntity;
    public abstract Task<Result<TDerived, TKey>> GetManyAsync<TDerived>(Expression<Func<TDerived, bool>> predicate = null, Options<TDerived> options = null, CancellationToken cancellationToken = default) where TDerived : TEntity;
    public abstract Task<Result<TDerived, TKey>> GetManyAsync<TDerived>(FilterDefinition<TDerived> filter, Options<TDerived> options = null, CancellationToken cancellationToken = default) where TDerived : TEntity;
    public abstract Task<TDerived> GetOneAsync<TDerived>(TKey id, CancellationToken cancellationToken = default) where TDerived : TEntity;
    public abstract Task<TDerived> GetOneAsync<TDerived>(Expression<Func<TDerived, bool>> predicate = null, OneOption<TDerived> options = null, CancellationToken cancellationToken = default) where TDerived : TEntity;
    public abstract Task<TDerived> GetOneAsync<TDerived>(FilterDefinition<TDerived> filter, OneOption<TDerived> options = null, CancellationToken cancellationToken = default) where TDerived : TEntity;
    public abstract Task<long> CountAsync<TDerived>(Expression<Func<TDerived, bool>> predicate = null, CancellationToken cancellationToken = default) where TDerived : TEntity;
    public abstract Task<long> CountAsync<TDerived>(FilterDefinition<TDerived> filter, CancellationToken cancellationToken = default) where TDerived : TEntity;

    public abstract Task<decimal> SumAsync(Expression<Func<TEntity, decimal>> field, Expression<Func<TEntity, bool>> predicate = null, CancellationToken cancellationToken = default);
    public abstract Task<decimal> AvgAsync(Expression<Func<TEntity, decimal>> field, Expression<Func<TEntity, bool>> predicate = null, CancellationToken cancellationToken = default);
    public abstract Task<TField> MinAsync<TField>(Expression<Func<TEntity, TField>> field, Expression<Func<TEntity, bool>> predicate = null, CancellationToken cancellationToken = default);
    public abstract Task<TField> MaxAsync<TField>(Expression<Func<TEntity, TField>> field, Expression<Func<TEntity, bool>> predicate = null, CancellationToken cancellationToken = default);

    public abstract Task<long> GetSizeAsync(CancellationToken cancellationToken = default);

    public abstract Task<Paging.CursorPage<TEntity>> GetPageAsync(
        int pageSize,
        Paging.PagePosition position,
        Expression<Func<TEntity, bool>> predicate = null,
        Expression<Func<TEntity, object>> sortBy = null,
        bool ascending = true,
        CancellationToken cancellationToken = default);

    public abstract Task<Paging.CursorPage<T>> GetPageProjectionAsync<T>(
        int pageSize,
        Paging.PagePosition position,
        Expression<Func<TEntity, T>> projection,
        Expression<Func<TEntity, bool>> predicate = null,
        Expression<Func<TEntity, object>> sortBy = null,
        bool ascending = true,
        CancellationToken cancellationToken = default);

    //Create
    public abstract Task AddAsync(TEntity entity, IClientSessionHandle session = null, CancellationToken cancellationToken = default);
    public abstract Task<bool> TryAddAsync(TEntity entity, IClientSessionHandle session = null, CancellationToken cancellationToken = default);
    public abstract Task AddManyAsync(IEnumerable<TEntity> entities, IClientSessionHandle session = null, CancellationToken cancellationToken = default);

    //Delete
    public abstract Task<TEntity> DeleteOneAsync(TKey id, IClientSessionHandle session = null, CancellationToken cancellationToken = default);

    //Other
    public abstract Task DropCollectionAsync();
    public abstract Task<bool> DropIfEmptyAsync();

    public abstract Task<T> ExecuteAsync<T>(Func<IMongoCollection<TEntity>, Task<T>> execute, Operation operation);
    public abstract Task<T> ExecuteAsync<T>(Func<IMongoCollection<TEntity>, CancellationToken, Task<T>> execute, Operation operation, CancellationToken cancellationToken);
    public abstract IAsyncEnumerable<T> ExecuteManyAsync<T>(Func<IMongoCollection<TEntity>, CancellationToken, Task<IAsyncCursor<T>>> queryFactory, CancellationToken cancellationToken = default);

    public abstract IAsyncEnumerable<TEntity> GetDirtyAsync();
    public abstract IReadOnlyList<IndexFailure> GetFailedIndices();

    internal abstract Task<StepResponse<IMongoCollection<TEntity>>> FetchCollectionAsync(bool initiate = true);
    internal abstract Task<bool> AssureIndex(IMongoCollection<TEntity> collection, bool forceAssure = false, bool throwOnException = false);
    internal abstract Task<(int Before, int After)> DropIndex(IMongoCollection<TEntity> collection);
    internal abstract Task CleanAsync(IMongoCollection<TEntity> collection);
    internal abstract Task<CleanInfo> CleanCollectionAsync(IMongoCollection<TEntity> collection, bool cleanGuids);
    internal abstract Task<CleanInfo> GetCleanInfoAsync();

    internal void InvokeAction(ActionEventArgs.ActionData actionData)
    {
        InvokeAction(actionData, _contextData.Value);
    }

    protected virtual Task InitAsync(IMongoCollection<TEntity> collection)
    {
        return Task.CompletedTask;
    }

    private ActionEventArgs.ContextData BuildContextData()
    {
        return new ActionEventArgs.ContextData
        {
            CollectionName = CollectionName,
            CollectionType = GetType().Name,
            DatabaseName = DatabaseName,
            EntityType = typeof(TEntity).Name,
            ServerName = ServerName
        };
    }

    //protected async ValueTask AssureFirewallAccessAsync()
    //{
    //    await _mongoDbService.AssureFirewallAccessAsync(true);
    //}
}
