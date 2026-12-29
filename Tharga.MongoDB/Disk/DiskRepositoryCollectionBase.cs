using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Tharga.MongoDB.Configuration;
using Tharga.MongoDB.Interception;
using Tharga.MongoDB.Internals;
using Constants = Tharga.MongoDB.Internals.Constants;

namespace Tharga.MongoDB.Disk;

public abstract class DiskRepositoryCollectionBase<TEntity, TKey> : RepositoryCollectionBase<TEntity, TKey>, IDiskRepositoryCollection<TEntity, TKey>
    where TEntity : EntityBase<TKey>
{
    private const int AutoFetchTargetBytes = 4 * 1024 * 1024;
    private const int AutoFetchMinimum = 100;
    // ReSharper disable once StaticMemberInGenericType -- one cache per entity type is intended; it is keyed by collection
    private static readonly ConcurrentDictionary<string, int> _autoFetchSizeCache = new();
    private readonly IExecuteLimiter _databaseExecutor;
    private readonly ICollectionPool _collectionPool;
    private readonly IInitiationLibrary _initiationLibrary;
    // ReSharper disable once StaticMemberInGenericType -- one lock map per entity type is intended; it is keyed by collection
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> _fetchLocks = new();
    private int? _autoFetchSize;

    /// <summary>
    /// Override this constructor for static collections.
    /// </summary>
    /// <param name="mongoDbServiceFactory"></param>
    /// <param name="logger"></param>
	protected DiskRepositoryCollectionBase(IMongoDbServiceFactory mongoDbServiceFactory, ILogger logger = null)
	    : this(mongoDbServiceFactory, logger, null)
    {
    }

    /// <summary>
    /// Use this constructor for dynamic collections together with ICollectionProvider.
    /// </summary>
    /// <param name="mongoDbServiceFactory"></param>
    /// <param name="logger"></param>
    /// <param name="databaseContext"></param>
    protected DiskRepositoryCollectionBase(IMongoDbServiceFactory mongoDbServiceFactory, ILogger logger, DatabaseContext databaseContext)
        : base(mongoDbServiceFactory, logger, databaseContext)
    {
        _databaseExecutor = ((MongoDbService)_mongoDbService).ExecuteLimiter;
        _collectionPool = ((MongoDbService)_mongoDbService).CollectionPool;
        _initiationLibrary = ((MongoDbService)_mongoDbService).InitiationLibrary;
    }

    public override int? FetchSize => base.FetchSize ?? _autoFetchSize;

    private MongoDbServiceFactory ServiceFactory => (MongoDbServiceFactory)_mongoDbServiceFactory;

    /// <summary>
    /// Runs the invocation-point interceptor chain. Returns a completed <see cref="ValueTask"/> and
    /// allocates nothing when no interceptor asked for that point.
    /// <para>
    /// Internal rather than private so the allocation characteristics of the no-interceptor path can
    /// be measured directly by tests — an accidental closure or an eagerly built
    /// <see cref="CollectionCallInfo"/> would otherwise be invisible until it showed up as
    /// gen-0 pressure in production.
    /// </para>
    /// </summary>
    internal ValueTask RunInvocationInterceptorsAsync(string functionName, Operation operation, CancellationToken cancellationToken)
    {
        var factory = ServiceFactory;
        if (!factory.HasInvocationInterceptors) return default;
        return RunInterceptorsAsync(factory, InterceptionPoint.Invocation, functionName, operation, cancellationToken);
    }

    /// <summary>
    /// Runs the enumeration-point interceptor chain. Returns a completed <see cref="ValueTask"/> and
    /// allocates nothing when no registered interceptor asked for that point — which is the norm,
    /// since the point exists for latency-shaping rather than policy.
    /// </summary>
    internal ValueTask RunEnumerationInterceptorsAsync(string functionName, CancellationToken cancellationToken)
    {
        var factory = ServiceFactory;
        if (!factory.HasEnumerationInterceptors) return default;
        return RunInterceptorsAsync(factory, InterceptionPoint.Enumeration, functionName, Operation.Read, cancellationToken);
    }

    /// <summary>
    /// Starts the invocation-point chain for an operation returning <c>IAsyncEnumerable</c>, whose
    /// body would otherwise not run until the caller enumerates.
    /// <para>
    /// Returns null when there is nothing left to await — either no interceptor wanted this point,
    /// or the whole chain completed synchronously (in which case a rejection has already been
    /// thrown, at the call site, which is where the caller can act on it). A non-null result is a
    /// chain still running, which the returned stream must await before yielding anything.
    /// </para>
    /// </summary>
    internal ValueTask? BeginInvocationInterception(string functionName, Operation operation, CancellationToken cancellationToken)
    {
        var factory = ServiceFactory;
        if (!factory.HasInvocationInterceptors) return null;

        var pending = RunInterceptorsAsync(factory, InterceptionPoint.Invocation, functionName, operation, cancellationToken);
        if (!pending.IsCompleted) return pending;

        pending.GetAwaiter().GetResult();
        return null;
    }

    /// <summary>
    /// Carries the enumeration-time token through to the inner stream so <c>.WithCancellation(...)</c>
    /// behaves the same whether or not interceptors are registered — without this the token would be
    /// silently dropped on the interceptor path.
    /// </summary>
    private static async IAsyncEnumerable<T> PrefixAwaitAsync<T>(ValueTask pending, IAsyncEnumerable<T> stream, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await pending.ConfigureAwait(false);

        await foreach (var item in stream.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            yield return item;
        }
    }

    private async ValueTask RunInterceptorsAsync(MongoDbServiceFactory factory, InterceptionPoint point, string functionName, Operation operation, CancellationToken cancellationToken)
    {
        CollectionCallInfo call = null;

        foreach (var interceptor in factory.Interceptors)
        {
            if (!interceptor.Points.HasFlag(point)) continue;

            call ??= BuildCallInfo(functionName, operation, point);
            var decision = await interceptor.BeforeCallAsync(call, cancellationToken).ConfigureAwait(false);
            if (decision.IsRejected) throw new CollectionAccessDeniedException(decision.Reason, call);
        }
    }

    private CollectionCallInfo BuildCallInfo(string functionName, Operation operation, InterceptionPoint point)
    {
        return new CollectionCallInfo
        {
            CollectionName = CollectionName,
            Operation = functionName,
            OperationType = operation,
            EntityType = typeof(TEntity),
            Point = point,
            ConfigurationName = ConfigurationName ?? Constants.DefaultConfigurationName,
            DatabaseName = DatabaseName,
            DatabaseContext = _databaseContext
        };
    }

    protected async Task<T> ExecuteAsync<T>(string functionName, Func<IMongoCollection<TEntity>, IClientSessionHandle, CancellationToken, Task<(T Data, int Count)>> action, Operation operation, CancellationToken cancellationToken = default, FilterDefinition<TEntity> filter = null, IClientSessionHandle session = null)
    {
        // Before FireCallStartEvent on purpose: a rejected call never reached the database, so it
        // must not appear in the monitor as a database call that happened.
        await RunInvocationInterceptorsAsync(functionName, operation, cancellationToken).ConfigureAwait(false);

        var callKey = Guid.NewGuid();
        var startAt = Stopwatch.GetTimestamp();
        var debugLog = _logger?.IsEnabled(LogLevel.Debug) == true;
        var recording = GetCallRecording(debugLog);
        var steps = recording.Steps ? new List<StepResponse>() : null;
        var count = -1;
        Func<string> filterJsonProvider = null;
        Func<CancellationToken, Task<string>> explainProvider = null;

        //NOTE: Register call started, in monitor
        if (recording.Call) FireCallStartEvent(functionName, operation, callKey);
        steps?.Add(new StepResponse { Timestamp = Stopwatch.GetTimestamp(), Step = nameof(FireCallStartEvent) });

        Exception exception = null;
        try
        {
            var response = await _databaseExecutor.ExecuteAsync(async ct =>
            {
                steps?.Add(new StepResponse { Timestamp = Stopwatch.GetTimestamp(), Step = "Queue" });

                var commandMonitor = steps == null ? null : ((MongoDbServiceFactory)_mongoDbServiceFactory).CommandMonitor;

                //NOTE: Fetch collection
                var fetchStartTimestamp = Stopwatch.GetTimestamp();
                var fetchCollectionStep = await FetchCollectionAsync();
                AddStep(steps, fetchCollectionStep, commandMonitor, fetchStartTimestamp);
                var collection = fetchCollectionStep.Value;

                //NOTE: Capture filter render and explain as lazy delegates — no allocation until the value is read.
                //Only for a recorded call: they reach the monitor through the call-end event.
                if (filter != null && recording.Call)
                {
                    var serializer = collection.DocumentSerializer;
                    var registry = collection.Settings.SerializerRegistry;
                    filterJsonProvider = () =>
                    {
                        try { return filter.Render(new RenderArgs<TEntity>(serializer, registry)).ToJson(); }
                        catch { return null; }
                    };
                    explainProvider = async explainCancellationToken =>
                    {
                        try
                        {
                            var command = new BsonDocument
                            {
                                { "explain", new BsonDocument
                                    {
                                        { "find", collection.CollectionNamespace.CollectionName },
                                        { "filter", filter.Render(new RenderArgs<TEntity>(serializer, registry)) }
                                    }
                                },
                                { "verbosity", "executionStats" }
                            };
                            var explanation = await collection.Database.RunCommandAsync<BsonDocument>(command, cancellationToken: explainCancellationToken);
                            return explanation.ToJson(new JsonWriterSettings { Indent = true });
                        }
                        catch { return null; }
                    };
                }

                //NOTE: Handle index depending on operation. Skip under an active session — MongoDB forbids index DDL inside a transaction.
                if (session == null)
                {
                    var indexStartTimestamp = Stopwatch.GetTimestamp();
                    await OperationIndexManagement(operation, collection);
                    if (steps != null) AddStep(steps, new StepResponse { Timestamp = Stopwatch.GetTimestamp(), Step = nameof(OperationIndexManagement) }, commandMonitor, indexStartTimestamp);
                }
                else
                {
                    steps?.Add(new StepResponse { Timestamp = Stopwatch.GetTimestamp(), Step = "IndexAssureSkipped", Message = "Skipped — transaction active." });
                }

                //NOTE: Set collection context for FlexibleGuidSerializer warnings
                FlexibleGuidSerializer.CollectionContext = ProtectedCollectionName;

                //NOTE: Perform action
                var actionStartTimestamp = Stopwatch.GetTimestamp();
                var response = await action.Invoke(collection, session, ct);
                if (steps != null)
                {
                    var actionEndTimestamp = Stopwatch.GetTimestamp();
                    steps.Add(new StepResponse { Timestamp = actionEndTimestamp, Step = "Action", Message = FormatDriverCommands(commandMonitor, actionStartTimestamp, actionEndTimestamp) });
                }

                return response;
            }, _mongoDbService.GetServerKey(), _mongoDbService.GetMaxConnectionPoolSize(), BuildCallContext(callKey, functionName, operation, filter), cancellationToken);

            count = response.Result.Count;
            return response.Result.Data;
        }
        catch (Exception e)
        {
            exception = e;
            HandleOperationException(functionName, e);
            throw;
        }
        finally
        {
            //NOTE: Finalize
            var endTimestamp = Stopwatch.GetTimestamp();
            var elapsed = GetElapsed(startAt, endTimestamp);
            IReadOnlyList<CallStepInfo> callSteps = [];
            if (steps != null)
            {
                steps.Add(new StepResponse { Timestamp = endTimestamp, Step = "Finalize" });
                callSteps = ToCallSteps(steps, startAt);
            }

            if (recording.Call)
                ((MongoDbServiceFactory)_mongoDbServiceFactory).OnCallEnd(this, new CallEndEventArgs(callKey, elapsed, exception, count, callSteps, filterJsonProvider, explainProvider));

            if (debugLog)
            {
                var ss = string.Join(", ", callSteps.Select(x => $"{x.Step}: {x.Delta.TotalMilliseconds}"));
                _logger.LogDebug("Measured {Action} in {Elapsed} ms. {Details} [{steps}]", $"MongoDB.{CollectionName}.{functionName}", elapsed, MeasureDetails, ss);
            }
        }
    }

    // ReSharper disable once StaticMemberInGenericType -- the same constant text for every entity type
    private static readonly string MeasureDetails = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
    {
        { "Monitor", "MongoDB" },
        { "Method", "Measure" },
    });

    /// <summary>
    /// What a call records, decided once at its start (#186). The step timeline (a step per stage, with the driver
    /// commands) is built only when something reads it: a consumer of steps, <see cref="CallRecordingLevel.Full"/>, or
    /// the debug log of step timings. While nothing consumes calls under <see cref="CallRecordingLevel.WhenConsumed"/>,
    /// the call events are skipped as well. Without a recording state (no monitor wiring) everything is recorded.
    /// The factory still gates each event, so a change of state during the call is handled there.
    /// </summary>
    private (bool Call, bool Steps) GetCallRecording(bool debugLog)
    {
        var state = ((MongoDbServiceFactory)_mongoDbServiceFactory).RecordingState;
        if (state == null) return (true, true);
        return (state.ShouldRecord, state.ShouldRecordSteps || debugLog);
    }

    private static void AddStep(List<StepResponse> steps, StepResponse step, ICommandMonitorService commandMonitor, long sinceTimestamp)
    {
        if (steps == null) return;
        var message = FormatDriverCommands(commandMonitor, sinceTimestamp, Stopwatch.GetTimestamp());
        steps.Add(message != null ? step with { Message = message } : step);
    }

    private static List<CallStepInfo> ToCallSteps(List<StepResponse> steps, long startAt)
    {
        var callSteps = new List<CallStepInfo>(steps.Count);
        for (var i = 0; i < steps.Count; i++)
        {
            var from = i == 0 ? startAt : steps[i - 1].Timestamp;
            callSteps.Add(new CallStepInfo { Step = steps[i].Step, Delta = GetElapsed(from, steps[i].Timestamp), Message = steps[i].Message });
        }

        return callSteps;
    }

    private void FireCallStartEvent(string functionName, Operation operation, Guid callKey)
    {
        var fingerprint = new CollectionFingerprint { ConfigurationName = ConfigurationName ?? Constants.DefaultConfigurationName, DatabaseName = DatabaseName, CollectionName = CollectionName };
        ((MongoDbServiceFactory)_mongoDbServiceFactory).OnCallStart(this, new CallStartEventArgs(callKey, fingerprint, functionName, operation, _mongoDbServiceFactory.SourceName));
    }

    // Metadata handed to the limiter so it can report what is queued vs executing. The filter renders lazily
    // (only when in-flight calls are inspected, e.g. via MCP) using the default serializer registry, so it is
    // available while the call is still queued — without touching the collection.
    private ExecuteCallContext BuildCallContext(Guid callKey, string functionName, Operation operation, FilterDefinition<TEntity> filter)
    {
        return new ExecuteCallContext
        {
            CallKey = callKey,
            ConfigurationName = ConfigurationName ?? Constants.DefaultConfigurationName,
            DatabaseName = DatabaseName,
            CollectionName = CollectionName,
            FunctionName = functionName,
            Operation = operation,
            FilterProvider = BuildQueuedFilterProvider(filter),
        };
    }

    private static Func<string> BuildQueuedFilterProvider(FilterDefinition<TEntity> filter)
    {
        if (filter == null) return null;
        return () =>
        {
            try
            {
                var serializer = BsonSerializer.LookupSerializer<TEntity>();
                return filter.Render(new RenderArgs<TEntity>(serializer, BsonSerializer.SerializerRegistry)).ToJson();
            }
            catch { return null; }
        };
    }

    private async Task OperationIndexManagement(Operation operation, IMongoCollection<TEntity> collection)
    {
        // Per the failed-index-recheck feature: index assurance is once-per-session at
        // first access. Update / Delete no longer arm a re-check on subsequent writes —
        // recovery from a failed index goes through the explicit paths
        // (RestoreIndexAsync, the FailedIndexRecheckService background sweep, or
        // TouchAsync) instead of being driven by data-write cadence.
        switch (operation)
        {
            case Operation.Read:
            case Operation.Delete:
                break;
            case Operation.Create:
            case Operation.Update:
                await AssureIndex(collection);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(operation), operation, null);
        }
    }

    //Read
    // NOTE: The streaming entry points below are deliberately NOT iterators. An `async
    // IAsyncEnumerable` method defers its entire body until the first MoveNextAsync, which would
    // push invocation-point interception to enumeration time — long after the caller made the
    // request, and after its ambient context may have gone. Each public entry point therefore runs
    // the chain eagerly and returns a separate iterator method that holds the actual work.
    public override IAsyncEnumerable<TEntity> GetAsync(Expression<Func<TEntity, bool>> predicate = null, Options<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        var filter = predicate != null
            ? Builders<TEntity>.Filter.Where(predicate)
            : Builders<TEntity>.Filter.Empty;

        return GetAsync(filter, options, cancellationToken);
    }

    public override IAsyncEnumerable<TEntity> GetAsync(FilterDefinition<TEntity> filter, Options<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        var pending = BeginInvocationInterception(nameof(GetAsync), Operation.Read, cancellationToken);
        var stream = GetIteratorAsync(filter, options, cancellationToken);
        return pending == null ? stream : PrefixAwaitAsync(pending.Value, stream);
    }

    private async IAsyncEnumerable<TEntity> GetIteratorAsync(FilterDefinition<TEntity> filter, Options<TEntity> options, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        options ??= new Options<TEntity>();

        await EnsureAutoFetchSizeAsync();

        var effectiveFilter = filter ?? FilterDefinition<TEntity>.Empty;
        var findOptions = new FindOptions<TEntity, TEntity>
        {
            Sort = options.Sort,
            Collation = options.Collation,
            Limit = options.Limit,
            Skip = options.Skip,
            BatchSize = options.FetchSize ?? FetchSize
        };
        if (options.Projection != null) findOptions.Projection = options.Projection;

        await foreach (var item in StreamCursorAsync(
            nameof(GetAsync),
            (c, ct) => c.FindAsync(effectiveFilter, findOptions, ct),
            (c, item) => CleanEntityAsync(c, item),
            filter,
            cancellationToken))
        {
            yield return item;
        }
    }

    public override IAsyncEnumerable<T> GetProjectionAsync<T>(Expression<Func<TEntity, bool>> predicate = null, Options<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        var filter = predicate != null
            ? Builders<TEntity>.Filter.Where(predicate)
            : FilterDefinition<TEntity>.Empty;

        return GetProjectionAsync<T>(filter, options, cancellationToken);
    }

    public override IAsyncEnumerable<T> GetProjectionAsync<T>(FilterDefinition<TEntity> filter, Options<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        var pending = BeginInvocationInterception(nameof(GetProjectionAsync), Operation.Read, cancellationToken);
        var stream = GetProjectionIteratorAsync<T>(filter, options, cancellationToken);
        return pending == null ? stream : PrefixAwaitAsync(pending.Value, stream);
    }

    private async IAsyncEnumerable<T> GetProjectionIteratorAsync<T>(FilterDefinition<TEntity> filter, Options<TEntity> options, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        options ??= new Options<TEntity>();

        await EnsureAutoFetchSizeAsync();

        var effectiveFilter = filter ?? FilterDefinition<TEntity>.Empty;
        var findOptions = new FindOptions<TEntity, T>
        {
            Projection = options.Projection ?? BuildProjection<T>(),
            Sort = options.Sort,
            Collation = options.Collation,
            Limit = options.Limit,
            Skip = options.Skip,
            BatchSize = options.FetchSize ?? FetchSize
        };

        await foreach (var item in StreamCursorAsync(
            nameof(GetProjectionAsync),
            (c, ct) => c.FindAsync(effectiveFilter, findOptions, ct),
            null,
            filter,
            cancellationToken))
        {
            yield return item;
        }
    }

    [Obsolete($"Use {nameof(GetManyAsync)} instead. This method will be deprecated.")]
    public virtual Task<Result<TEntity, TKey>> QueryAsync(Expression<Func<TEntity, bool>> predicate = null, Options<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        return GetManyAsync(predicate, options, cancellationToken);
    }

    public override Task<Result<TEntity, TKey>> GetManyAsync(Expression<Func<TEntity, bool>> predicate = null, Options<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        var filter = predicate != null
            ? Builders<TEntity>.Filter.Where(predicate)
            : FilterDefinition<TEntity>.Empty;

        return GetManyAsync(filter, options, cancellationToken);
    }

    [Obsolete($"Use {nameof(GetManyAsync)} instead. This method will be deprecated.")]
    public virtual Task<Result<TEntity, TKey>> QueryAsync(FilterDefinition<TEntity> filter, Options<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        return GetManyAsync(filter, options, cancellationToken);
    }

    public override async Task<Result<TEntity, TKey>> GetManyAsync(FilterDefinition<TEntity> filter, Options<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        filter ??= new FilterDefinitionBuilder<TEntity>().Empty;
        options ??= new Options<TEntity>();

        await EnsureAutoFetchSizeAsync();

        if (options.Limit == null)
        {
            var defaultLimit = options.FetchSize ?? FetchSize ?? 1000;
            options = options with { Limit = defaultLimit };
            _logger?.LogWarning("GetManyAsync called without limit. Defaulting to {limit} for collection {collection}.", defaultLimit, ProtectedCollectionName);
        }

        return await ExecuteAsync(nameof(GetManyAsync), async (collection, _, ct) =>
        {
            var o = BuildOptions(options);
            var cursor = await FindAsync(collection, filter, ct, o);
            var items = await BuildList(collection, cursor, ct).ToArrayAsync(ct);

            var totalCount = items.Length;
            if (options?.Limit != null && (items.Length >= options.Limit || options.Skip > 0))
            {
                totalCount = (int)await collection.CountDocumentsAsync(filter, BuildCountOptions(options), ct);
            }

            return (new Result<TEntity, TKey>
            {
                Items = items,
                TotalCount = totalCount
            }, items.Length);
        }, Operation.Read, cancellationToken, filter);
    }

    public override Task<Result<T>> GetManyProjectionAsync<T>(Expression<Func<TEntity, bool>> predicate = null, Options<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        var filter = predicate != null
            ? Builders<TEntity>.Filter.Where(predicate)
            : Builders<TEntity>.Filter.Empty;

        return GetManyProjectionAsync<T>(filter, options, cancellationToken);
    }

    public override async Task<Result<T>> GetManyProjectionAsync<T>(FilterDefinition<TEntity> filter, Options<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        options ??= new Options<TEntity>();

        await EnsureAutoFetchSizeAsync();

        if (options.Limit == null)
        {
            var defaultLimit = options.FetchSize ?? FetchSize ?? 1000;
            options = options with { Limit = defaultLimit };
            _logger?.LogWarning("GetManyProjectionAsync called without limit. Defaulting to {limit} for collection {collection}.", defaultLimit, ProtectedCollectionName);
        }

        return await ExecuteAsync(nameof(GetManyProjectionAsync), async (collection, _, ct) =>
        {
            var findOptions = options == null
                ? new FindOptions<TEntity, T>
                {
                    Projection = BuildProjection<T>(),
                }
                : new FindOptions<TEntity, T>
                {
                    Projection = options.Projection ?? BuildProjection<T>(),
                    Sort = options.Sort,
                    Collation = options.Collation,
                    Limit = options.Limit,
                    Skip = options.Skip
                };

            var items = new List<T>();
            var usedFilter = filter ?? FilterDefinition<TEntity>.Empty;

            using var cursor = await collection.FindAsync(usedFilter, findOptions, ct);

            //NOTE: The result is bounded by Limit, as in GetManyAsync. FetchSize is a batch size, not a result limit.
            while (await cursor.MoveNextAsync(ct))
            {
                items.AddRange(cursor.Current);
            }

            var totalCount = items.Count;
            if (options?.Limit != null && items.Count >= options.Limit)
            {
                totalCount = (int)await collection.CountDocumentsAsync(usedFilter, BuildCountOptions(options), ct);
            }

            return (new Result<T> { Items = items.ToArray(), TotalCount = totalCount }, items.Count);
        }, Operation.Read, cancellationToken, filter);
    }

    public override async Task<TEntity> GetOneAsync(TKey id, CancellationToken cancellationToken = default)
    {
        var filter = Builders<TEntity>.Filter.Eq(x => x.Id, id);
        return await ExecuteAsync(nameof(GetOneAsync), async (collection, _, ct) =>
        {
            var item = await collection.Find(filter).Limit(1).SingleOrDefaultAsync(ct);
            return (await CleanEntityAsync(collection, item), item == null ? 0 : 1);
        }, Operation.Read, cancellationToken, filter);
    }

    public override Task<TEntity> GetOneAsync(Expression<Func<TEntity, bool>> predicate, OneOption<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        var filter = predicate == null ? FilterDefinition<TEntity>.Empty : new ExpressionFilterDefinition<TEntity>(predicate);
        return GetOneAsync(filter, options, cancellationToken);
    }

    public override async Task<TEntity> GetOneAsync(FilterDefinition<TEntity> filter, OneOption<TEntity> options = null, CancellationToken cancellationToken = default)
    {
        return await ExecuteAsync(nameof(GetOneAsync), async (collection, _, ct) =>
        {
            var sort = options?.Sort;
            var findFluent = collection.Find(filter).Sort(sort).Limit(2);
            TEntity item;
            switch (options?.Mode)
            {
                case null:
                case EMode.SingleOrDefault:
                    item = await findFluent.SingleOrDefaultAsync(cancellationToken: ct);
                    break;
                case EMode.Single:
                    item = await findFluent.SingleAsync(cancellationToken: ct);
                    break;
                case EMode.FirstOrDefault:
                    item = await findFluent.FirstOrDefaultAsync(cancellationToken: ct);
                    break;
                case EMode.First:
                    item = await findFluent.FirstAsync(cancellationToken: ct);
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }

            return (await CleanEntityAsync(collection, item), item == null ? 0 : 1);
        }, Operation.Read, cancellationToken, filter);
    }

    public override Task<long> CountAsync(Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default)
    {
        var filter = predicate == null ? FilterDefinition<TEntity>.Empty : new ExpressionFilterDefinition<TEntity>(predicate);
        return CountAsync(filter, cancellationToken);
    }

    public override async Task<long> CountAsync(FilterDefinition<TEntity> filter, CancellationToken cancellationToken = default)
    {
        return await ExecuteAsync(nameof(CountAsync), async (collection, _, ct) =>
        {
            var count = await collection.CountDocumentsAsync(filter, cancellationToken: ct);
            return (count, (int)count);
        }, Operation.Read, cancellationToken, filter);
    }

    // Reads of a derived type (#180). Each one reads the base collection with a filter on the discriminator, built by
    // DerivedTypes at the time of the call, and deserializes the documents as TDerived. The collection's Types are
    // registered first: otherwise the first read in a process, which runs before the collection is initiated, would
    // not match the subtypes listed there.

    public override IAsyncEnumerable<TDerived> GetAsync<TDerived>(Expression<Func<TDerived, bool>> predicate = null, Options<TDerived> options = null, CancellationToken cancellationToken = default)
    {
        return GetAsync(DerivedFilter(predicate), options, cancellationToken);
    }

    public override IAsyncEnumerable<TDerived> GetAsync<TDerived>(FilterDefinition<TDerived> filter, Options<TDerived> options = null, CancellationToken cancellationToken = default)
    {
        var pending = BeginInvocationInterception(nameof(GetAsync), Operation.Read, cancellationToken);
        var stream = GetDerivedIteratorAsync(filter, options, cancellationToken);
        return pending == null ? stream : PrefixAwaitAsync(pending.Value, stream);
    }

    private async IAsyncEnumerable<TDerived> GetDerivedIteratorAsync<TDerived>(FilterDefinition<TDerived> filter, Options<TDerived> options, [EnumeratorCancellation] CancellationToken cancellationToken) where TDerived : TEntity
    {
        options ??= new Options<TDerived>();

        await EnsureAutoFetchSizeAsync();

        RegisterTypes();
        var effectiveFilter = DerivedTypes.Filter<TEntity, TDerived>(filter);
        var findOptions = BuildDerivedFindOptions(options);
        findOptions.BatchSize = options.FetchSize ?? FetchSize;

        await foreach (var item in StreamCursorAsync(
            nameof(GetAsync),
            (c, ct) => c.FindAsync(effectiveFilter, findOptions, ct),
            async (c, item) => (TDerived)await CleanEntityAsync(c, (TEntity)item),
            effectiveFilter,
            cancellationToken))
        {
            yield return item;
        }
    }

    public override Task<Result<TDerived, TKey>> GetManyAsync<TDerived>(Expression<Func<TDerived, bool>> predicate = null, Options<TDerived> options = null, CancellationToken cancellationToken = default)
    {
        return GetManyAsync(DerivedFilter(predicate), options, cancellationToken);
    }

    public override async Task<Result<TDerived, TKey>> GetManyAsync<TDerived>(FilterDefinition<TDerived> filter, Options<TDerived> options = null, CancellationToken cancellationToken = default)
    {
        options ??= new Options<TDerived>();

        await EnsureAutoFetchSizeAsync();

        if (options.Limit == null)
        {
            var defaultLimit = options.FetchSize ?? FetchSize ?? 1000;
            options = options with { Limit = defaultLimit };
            _logger?.LogWarning("GetManyAsync called without limit. Defaulting to {limit} for collection {collection}.", defaultLimit, ProtectedCollectionName);
        }

        RegisterTypes();
        var effectiveFilter = DerivedTypes.Filter<TEntity, TDerived>(filter);
        var findOptions = BuildDerivedFindOptions(options);

        return await ExecuteAsync(nameof(GetManyAsync), async (collection, _, ct) =>
        {
            var items = new List<TDerived>();
            using (var cursor = await collection.FindAsync(effectiveFilter, findOptions, ct))
            {
                while (await cursor.MoveNextAsync(ct))
                {
                    foreach (var item in cursor.Current)
                    {
                        items.Add((TDerived)await CleanEntityAsync(collection, (TEntity)item));
                    }
                }
            }

            var totalCount = items.Count;
            if (items.Count >= options.Limit || options.Skip > 0)
            {
                var countOptions = options.Collation == null ? null : new CountOptions { Collation = options.Collation };
                totalCount = (int)await collection.CountDocumentsAsync(effectiveFilter, countOptions, ct);
            }

            return (new Result<TDerived, TKey> { Items = items.ToArray(), TotalCount = totalCount }, items.Count);
        }, Operation.Read, cancellationToken, effectiveFilter);
    }

    public override Task<TDerived> GetOneAsync<TDerived>(TKey id, CancellationToken cancellationToken = default)
    {
        return GetOneAsync(Builders<TDerived>.Filter.Eq(x => x.Id, id), OneOption<TDerived>.SingleOrDefault, cancellationToken);
    }

    public override Task<TDerived> GetOneAsync<TDerived>(Expression<Func<TDerived, bool>> predicate = null, OneOption<TDerived> options = null, CancellationToken cancellationToken = default)
    {
        return GetOneAsync(DerivedFilter(predicate), options, cancellationToken);
    }

    public override async Task<TDerived> GetOneAsync<TDerived>(FilterDefinition<TDerived> filter, OneOption<TDerived> options = null, CancellationToken cancellationToken = default)
    {
        RegisterTypes();
        var effectiveFilter = DerivedTypes.Filter<TEntity, TDerived>(filter);
        var sort = DerivedTypes.Sort<TEntity, TDerived>(options?.Sort);

        return await ExecuteAsync(nameof(GetOneAsync), async (collection, _, ct) =>
        {
            var findFluent = collection.Find(effectiveFilter).Sort(sort).Limit(2).As<TDerived>();
            var item = options?.Mode switch
            {
                null or EMode.SingleOrDefault => await findFluent.SingleOrDefaultAsync(ct),
                EMode.Single => await findFluent.SingleAsync(ct),
                EMode.FirstOrDefault => await findFluent.FirstOrDefaultAsync(ct),
                EMode.First => await findFluent.FirstAsync(ct),
                _ => throw new ArgumentOutOfRangeException(nameof(options), options.Mode, null)
            };

            return ((TDerived)await CleanEntityAsync(collection, (TEntity)item), item == null ? 0 : 1);
        }, Operation.Read, cancellationToken, effectiveFilter);
    }

    public override Task<long> CountAsync<TDerived>(Expression<Func<TDerived, bool>> predicate = null, CancellationToken cancellationToken = default)
    {
        return CountAsync(DerivedFilter(predicate), cancellationToken);
    }

    public override async Task<long> CountAsync<TDerived>(FilterDefinition<TDerived> filter, CancellationToken cancellationToken = default)
    {
        RegisterTypes();
        var effectiveFilter = DerivedTypes.Filter<TEntity, TDerived>(filter);

        return await ExecuteAsync(nameof(CountAsync), async (collection, _, ct) =>
        {
            var count = await collection.CountDocumentsAsync(effectiveFilter, cancellationToken: ct);
            return (count, (int)count);
        }, Operation.Read, cancellationToken, effectiveFilter);
    }

    private static FilterDefinition<TDerived> DerivedFilter<TDerived>(Expression<Func<TDerived, bool>> predicate) where TDerived : TEntity
    {
        return predicate != null ? Builders<TDerived>.Filter.Where(predicate) : FilterDefinition<TDerived>.Empty;
    }

    private static FindOptions<TEntity, TDerived> BuildDerivedFindOptions<TDerived>(Options<TDerived> options) where TDerived : TEntity
    {
        return new FindOptions<TEntity, TDerived>
        {
            Projection = DerivedTypes.Projection<TEntity, TDerived>(options.Projection),
            Sort = DerivedTypes.Sort<TEntity, TDerived>(options.Sort),
            Collation = options.Collation,
            Limit = options.Limit,
            Skip = options.Skip,
        };
    }

    public override async Task<long> EstimatedCountAsync(CancellationToken cancellationToken = default)
    {
        return await ExecuteAsync(nameof(EstimatedCountAsync), async (collection, _, ct) =>
        {
            var count = await collection.EstimatedDocumentCountAsync(cancellationToken: ct);
            return (count, (int)count);
        }, Operation.Read, cancellationToken);
    }

    public override async Task<decimal> SumAsync(Expression<Func<TEntity, decimal>> field, Expression<Func<TEntity, bool>> predicate = null, CancellationToken cancellationToken = default)
    {
        var filter = predicate == null ? FilterDefinition<TEntity>.Empty : new ExpressionFilterDefinition<TEntity>(predicate);
        return await ExecuteAsync(nameof(SumAsync), async (collection, _, ct) =>
        {
            var fieldName = GetFieldName(field, collection);
            var pipeline = BuildAggregationPipeline(filter, new BsonDocument("$sum", "$" + fieldName));
            var result = await collection.Aggregate(pipeline, cancellationToken: ct).FirstOrDefaultAsync(ct);
            var value = result?["result"].ToDecimal() ?? 0m;
            return (value, 1);
        }, Operation.Read, cancellationToken, filter);
    }

    public override async Task<decimal> AvgAsync(Expression<Func<TEntity, decimal>> field, Expression<Func<TEntity, bool>> predicate = null, CancellationToken cancellationToken = default)
    {
        var filter = predicate == null ? FilterDefinition<TEntity>.Empty : new ExpressionFilterDefinition<TEntity>(predicate);
        return await ExecuteAsync(nameof(AvgAsync), async (collection, _, ct) =>
        {
            var fieldName = GetFieldName(field, collection);
            var pipeline = BuildAggregationPipeline(filter, new BsonDocument("$avg", "$" + fieldName));
            var result = await collection.Aggregate(pipeline, cancellationToken: ct).FirstOrDefaultAsync(ct);
            var value = result?["result"].ToDecimal() ?? 0m;
            return (value, 1);
        }, Operation.Read, cancellationToken, filter);
    }

    public override async Task<TField> MinAsync<TField>(Expression<Func<TEntity, TField>> field, Expression<Func<TEntity, bool>> predicate = null, CancellationToken cancellationToken = default)
    {
        var filter = predicate == null ? FilterDefinition<TEntity>.Empty : new ExpressionFilterDefinition<TEntity>(predicate);
        return await ExecuteAsync(nameof(MinAsync), async (collection, _, ct) =>
        {
            var fieldName = GetFieldName(field, collection);
            var pipeline = BuildAggregationPipeline(filter, new BsonDocument("$min", "$" + fieldName));
            var result = await collection.Aggregate(pipeline, cancellationToken: ct).FirstOrDefaultAsync(ct);
            var value = result != null ? BsonSerializer.Deserialize<TField>(result["result"].ToJson()) : default;
            return (value, 1);
        }, Operation.Read, cancellationToken, filter);
    }

    public override async Task<TField> MaxAsync<TField>(Expression<Func<TEntity, TField>> field, Expression<Func<TEntity, bool>> predicate = null, CancellationToken cancellationToken = default)
    {
        var filter = predicate == null ? FilterDefinition<TEntity>.Empty : new ExpressionFilterDefinition<TEntity>(predicate);
        return await ExecuteAsync(nameof(MaxAsync), async (collection, _, ct) =>
        {
            var fieldName = GetFieldName(field, collection);
            var pipeline = BuildAggregationPipeline(filter, new BsonDocument("$max", "$" + fieldName));
            var result = await collection.Aggregate(pipeline, cancellationToken: ct).FirstOrDefaultAsync(ct);
            var value = result != null ? BsonSerializer.Deserialize<TField>(result["result"].ToJson()) : default;
            return (value, 1);
        }, Operation.Read, cancellationToken, filter);
    }

    private static PipelineDefinition<TEntity, BsonDocument> BuildAggregationPipeline(FilterDefinition<TEntity> filter, BsonDocument accumulator)
    {
        var stages = new List<IPipelineStageDefinition>();

        if (filter != FilterDefinition<TEntity>.Empty)
        {
            stages.Add(PipelineStageDefinitionBuilder.Match(filter));
        }

        stages.Add(new BsonDocumentPipelineStageDefinition<TEntity, BsonDocument>(
            new BsonDocument("$group", new BsonDocument
            {
                { "_id", BsonNull.Value },
                { "result", accumulator }
            })));

        return new PipelineStagePipelineDefinition<TEntity, BsonDocument>(stages);
    }

    private static string GetFieldName<TField>(Expression<Func<TEntity, TField>> field, IMongoCollection<TEntity> collection)
    {
        var renderArgs = new RenderArgs<TEntity>(collection.DocumentSerializer, collection.Settings.SerializerRegistry);
        var fieldDefinition = new ExpressionFieldDefinition<TEntity, TField>(field);
        return fieldDefinition.Render(renderArgs).FieldName;
    }

    public override async Task<long> GetSizeAsync(CancellationToken cancellationToken = default)
    {
        return await ExecuteAsync(nameof(GetSizeAsync), (_, _, _) => Task.FromResult((_mongoDbService.GetSize(ProtectedCollectionName), 1)),Operation.Read, cancellationToken);
    }

    public override async Task<Paging.CursorPage<TEntity>> GetPageAsync(
        int pageSize,
        Paging.PagePosition position,
        Expression<Func<TEntity, bool>> predicate = null,
        Expression<Func<TEntity, object>> sortBy = null,
        bool ascending = true,
        CancellationToken cancellationToken = default)
    {
        if (pageSize <= 0) throw new ArgumentOutOfRangeException(nameof(pageSize), "pageSize must be > 0.");

        return await ExecuteAsync(nameof(GetPageAsync), async (collection, _, ct) =>
        {
            var page = await FetchPageAsync(collection, pageSize, position, predicate, sortBy, ascending, ct);
            return (page, page.Items.Length);
        }, Operation.Read, cancellationToken, filter: predicate != null ? Builders<TEntity>.Filter.Where(predicate) : null);
    }

    public override async Task<Paging.CursorPage<T>> GetPageProjectionAsync<T>(
        int pageSize,
        Paging.PagePosition position,
        Expression<Func<TEntity, T>> projection,
        Expression<Func<TEntity, bool>> predicate = null,
        Expression<Func<TEntity, object>> sortBy = null,
        bool ascending = true,
        CancellationToken cancellationToken = default)
    {
        if (pageSize <= 0) throw new ArgumentOutOfRangeException(nameof(pageSize), "pageSize must be > 0.");
        if (projection == null) throw new ArgumentNullException(nameof(projection));

        var compiled = projection.Compile();

        return await ExecuteAsync(nameof(GetPageProjectionAsync), async (collection, _, ct) =>
        {
            var entityPage = await FetchPageAsync(collection, pageSize, position, predicate, sortBy, ascending, ct);
            var projected = new T[entityPage.Items.Length];
            for (var i = 0; i < entityPage.Items.Length; i++) projected[i] = compiled(entityPage.Items[i]);

            var page = new Paging.CursorPage<T>(projected, entityPage.FirstCursor, entityPage.LastCursor, entityPage.HasNext, entityPage.HasPrevious);
            return (page, page.Items.Length);
        }, Operation.Read, cancellationToken, filter: predicate != null ? Builders<TEntity>.Filter.Where(predicate) : null);
    }

    private async Task<Paging.CursorPage<TEntity>> FetchPageAsync(
        IMongoCollection<TEntity> collection,
        int pageSize,
        Paging.PagePosition position,
        Expression<Func<TEntity, bool>> predicate,
        Expression<Func<TEntity, object>> sortBy,
        bool ascending,
        CancellationToken cancellationToken)
    {
        var sortFieldPath = ResolveSortFieldPath(sortBy);

        // Sort-mismatch detection: a cursor issued for sort A can't be used with sort B.
        if (position.Kind is Paging.PagePosition.PositionKind.After or Paging.PagePosition.PositionKind.Before)
        {
            position.Cursor.ValidateForSort(sortFieldPath, ascending);
        }

        // Plan: cursor filter, actual sort direction, whether to reverse in memory.
        FilterDefinition<TEntity> cursorFilter = null;
        bool finalAscending = ascending;
        bool reverseInMemory = false;

        switch (position.Kind)
        {
            case Paging.PagePosition.PositionKind.First:
                break;
            case Paging.PagePosition.PositionKind.Last:
                finalAscending = !ascending;
                reverseInMemory = true;
                break;
            case Paging.PagePosition.PositionKind.After:
                cursorFilter = BuildCursorFilter(sortFieldPath, position.Cursor, ascending, goForward: true);
                break;
            case Paging.PagePosition.PositionKind.Before:
                cursorFilter = BuildCursorFilter(sortFieldPath, position.Cursor, ascending, goForward: false);
                finalAscending = !ascending;
                reverseInMemory = true;
                break;
        }

        var finalFilter = ComposeFilter(predicate, cursorFilter);
        var sortDef = BuildSortDefinition(sortFieldPath, finalAscending);
        var skipCount = position.PageStep * pageSize;

        var items = await collection.Find(finalFilter)
            .Sort(sortDef)
            .Skip(skipCount)
            .Limit(pageSize)
            .ToListAsync(cancellationToken);

        if (reverseInMemory) items.Reverse();

        if (items.Count == 0)
        {
            return new Paging.CursorPage<TEntity>(Array.Empty<TEntity>(), Paging.CursorToken.Empty, Paging.CursorToken.Empty, HasNext: false, HasPrevious: false);
        }

        var firstCursor = Paging.CursorToken.From<TEntity, TKey>(items[0], sortBy, ascending);
        var lastCursor = Paging.CursorToken.From<TEntity, TKey>(items[items.Count - 1], sortBy, ascending);

        // Probe HasNext (any matching doc strictly after lastCursor in the natural sort order).
        var afterFilter = ComposeFilter(predicate, BuildCursorFilter(sortFieldPath, lastCursor, ascending, goForward: true));
        var hasNext = await collection.Find(afterFilter).Limit(1).AnyAsync(cancellationToken);

        // Probe HasPrevious (any matching doc strictly before firstCursor in the natural sort order).
        var beforeFilter = ComposeFilter(predicate, BuildCursorFilter(sortFieldPath, firstCursor, ascending, goForward: false));
        var hasPrevious = await collection.Find(beforeFilter).Limit(1).AnyAsync(cancellationToken);

        return new Paging.CursorPage<TEntity>(items.ToArray(), firstCursor, lastCursor, hasNext, hasPrevious);
    }

    private static string ResolveSortFieldPath(Expression<Func<TEntity, object>> sortBy)
    {
        if (sortBy == null) return "_id";
        var serializer = BsonSerializer.SerializerRegistry.GetSerializer<TEntity>();
        var args = new RenderArgs<TEntity>(serializer, BsonSerializer.SerializerRegistry);
        return new ExpressionFieldDefinition<TEntity, object>(sortBy).Render(args).FieldName;
    }

    private static FilterDefinition<TEntity> ComposeFilter(
        Expression<Func<TEntity, bool>> predicate,
        FilterDefinition<TEntity> cursorFilter)
    {
        if (predicate == null && cursorFilter == null) return Builders<TEntity>.Filter.Empty;
        if (predicate == null) return cursorFilter;
        var predicateFilter = Builders<TEntity>.Filter.Where(predicate);
        if (cursorFilter == null) return predicateFilter;
        return Builders<TEntity>.Filter.And(predicateFilter, cursorFilter);
    }

    private static SortDefinition<TEntity> BuildSortDefinition(string sortFieldPath, bool ascending)
    {
        var b = Builders<TEntity>.Sort;
        if (sortFieldPath == "_id")
        {
            return ascending ? b.Ascending("_id") : b.Descending("_id");
        }
        var sortField = ascending ? b.Ascending(sortFieldPath) : b.Descending(sortFieldPath);
        var idField = ascending ? b.Ascending("_id") : b.Descending("_id");
        return b.Combine(sortField, idField);
    }

    private static FilterDefinition<TEntity> BuildCursorFilter(
        string sortFieldPath,
        Paging.CursorToken cursor,
        bool ascending,
        bool goForward)
    {
        if (cursor.IsEmpty) return null;

        // Operator: $gt when (goForward == ascending), else $lt.
        // Forward in ascending sort = greater values; forward in descending sort = smaller values.
        var useGt = goForward == ascending;
        var b = Builders<TEntity>.Filter;

        if (sortFieldPath == "_id")
        {
            return useGt ? b.Gt("_id", cursor.Id) : b.Lt("_id", cursor.Id);
        }

        var sortFieldGtLt = useGt ? b.Gt(sortFieldPath, cursor.SortValue) : b.Lt(sortFieldPath, cursor.SortValue);
        var sortFieldEq = b.Eq(sortFieldPath, cursor.SortValue);
        var idGtLt = useGt ? b.Gt("_id", cursor.Id) : b.Lt("_id", cursor.Id);

        return b.Or(sortFieldGtLt, b.And(sortFieldEq, idGtLt));
    }

    //Create
    public override async Task AddAsync(TEntity entity, IClientSessionHandle session = null, CancellationToken cancellationToken = default)
    {
        await ExecuteAsync(nameof(AddAsync), async (collection, sess, ct) =>
        {
            await collection.InsertOneMaybeAsync(sess, entity, ct);
            return (true, 1);
        }, Operation.Create, cancellationToken, session: session);
    }

    public override async Task<bool> TryAddAsync(TEntity entity, IClientSessionHandle session = null, CancellationToken cancellationToken = default)
    {
        return await ExecuteAsync(nameof(TryAddAsync), async (collection, sess, ct) =>
        {
            try
            {
                await collection.InsertOneMaybeAsync(sess, entity, ct);
                return (true, 1);
            }
            catch (MongoWriteException)
            {
                return (false, 0);
            }

        }, Operation.Create, cancellationToken, session: session);
    }

    public override async Task AddManyAsync(IEnumerable<TEntity> entities, IClientSessionHandle session = null, CancellationToken cancellationToken = default)
    {
        await ExecuteAsync(nameof(AddManyAsync), async (collection, sess, ct) =>
        {
            var arr = entities.ToArray();
            await collection.InsertManyMaybeAsync(sess, arr, ct);
            return (true, arr.Length);
        }, Operation.Create, cancellationToken, session: session);
    }

    //Update
    public virtual async Task<EntityChangeResult<TEntity>> AddOrReplaceAsync(TEntity entity, IClientSessionHandle session = null, CancellationToken cancellationToken = default)
    {
        var filter = Builders<TEntity>.Filter.Eq(x => x.Id, entity.Id);
        return await ExecuteAsync(nameof(AddOrReplaceAsync), async (collection, sess, ct) =>
        {
            var current = await collection.FindOneAndReplaceMaybeAsync(sess, filter, entity, cancellationToken: ct);
            TEntity before = null;
            if (current == null)
            {
                await collection.InsertOneMaybeAsync(sess, entity, ct);
            }
            else
            {
                before = current;
            }

            return (new EntityChangeResult<TEntity>(before, entity), 1);
        }, Operation.Update, cancellationToken, filter: filter, session: session);
    }

    public virtual Task<EntityChangeResult<TEntity>> ReplaceOneAsync(TEntity entity, OneOption<TEntity> options = null, IClientSessionHandle session = null, CancellationToken cancellationToken = default)
    {
        var filter = Builders<TEntity>.Filter.Eq(x => x.Id, entity.Id);
        return ReplaceOneWithCheckAsync(entity, filter, options, session, cancellationToken);
    }

    public virtual Task<EntityChangeResult<TEntity>> ReplaceOneAsync(TEntity entity, FilterDefinition<TEntity> filter, OneOption<TEntity> options = null, IClientSessionHandle session = null, CancellationToken cancellationToken = default)
    {
        return ReplaceOneWithCheckAsync(entity, filter, options, session, cancellationToken);
    }

    private async Task<EntityChangeResult<TEntity>> ReplaceOneWithCheckAsync(TEntity entity, FilterDefinition<TEntity> filter, OneOption<TEntity> options, IClientSessionHandle session, CancellationToken cancellationToken)
    {
        if (entity == null) throw new ArgumentNullException(nameof(entity));

        return await ExecuteAsync(nameof(ReplaceOneWithCheckAsync), async (collection, sess, ct) =>
        {
            var sort = options?.Sort;
            var findFluent = collection.FindMaybe(sess, filter).Sort(sort).Limit(2);
            TEntity item;
            switch (options?.Mode)
            {
                case null:
                case EMode.SingleOrDefault:
                    item = await findFluent.SingleOrDefaultAsync(ct);
                    break;
                case EMode.Single:
                    item = await findFluent.SingleAsync(ct);
                    break;
                case EMode.FirstOrDefault:
                    {
                        var opt = new FindOneAndReplaceOptions<TEntity, TEntity> { Sort = sort };
                        var beforeUpdate = await collection.FindOneAndReplaceMaybeAsync(sess, filter, entity, opt, cancellationToken: ct);
                        return (new EntityChangeResult<TEntity>(beforeUpdate, entity), 1);
                    }
                case EMode.First:
                    item = await findFluent.FirstAsync(ct);
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }

            if (item == null) return (new EntityChangeResult<TEntity>(null, (TEntity)null), 0);

            filter = Builders<TEntity>.Filter.Eq(x => x.Id, item.Id);
            var before = await collection.FindOneAndReplaceMaybeAsync(sess, filter, entity, cancellationToken: ct);
            return (new EntityChangeResult<TEntity>(before, entity), 1);

        }, Operation.Update, cancellationToken, filter: filter, session: session);
    }

    public virtual Task<EntityChangeResult<TEntity>> UpdateOneAsync(TKey id, UpdateDefinition<TEntity> update, IClientSessionHandle session = null, CancellationToken cancellationToken = default)
    {
        var filter = Builders<TEntity>.Filter.Eq(x => x.Id, id);
        return UpdateOneAsync(filter, update, session: session, cancellationToken: cancellationToken);
    }

    public virtual async Task<EntityChangeResult<TEntity>> UpdateOneAsync(Expression<Func<TEntity, bool>> predicate, UpdateDefinition<TEntity> update, OneOption<TEntity> options = null, IClientSessionHandle session = null, CancellationToken cancellationToken = default)
    {
        var filter = Builders<TEntity>.Filter.Where(predicate);
        return await UpdateOneAsync(filter, update, options, session, cancellationToken);
    }

    public virtual async Task<EntityChangeResult<TEntity>> UpdateOneAsync(FilterDefinition<TEntity> filter, UpdateDefinition<TEntity> update, OneOption<TEntity> options = null, IClientSessionHandle session = null, CancellationToken cancellationToken = default)
    {
        if (filter == null) throw new ArgumentException(nameof(filter));
        if (update == null) throw new ArgumentException(nameof(update));

        var response = await ExecuteAsync(nameof(UpdateOneAsync), async (collection, sess, ct) =>
        {
            var sort = options?.Sort;
            var findFluent = collection.FindMaybe(sess, filter).Sort(sort).Limit(2);
            TEntity item;
            switch (options?.Mode)
            {
                case null:
                case EMode.SingleOrDefault:
                    item = await findFluent.SingleOrDefaultAsync(ct);
                    break;
                case EMode.Single:
                    item = await findFluent.SingleAsync(ct);
                    break;
                case EMode.FirstOrDefault:
                    {
                        var opt = new FindOneAndUpdateOptions<TEntity, TEntity>
                        {
                            Sort = options.Sort,
                            ReturnDocument = ReturnDocument.Before,
                            IsUpsert = false
                        };
                        item = await collection.FindOneAndUpdateMaybeAsync(sess, filter, update, opt, ct);
                        return (new EntityChangeResult<TEntity>(item, async () => item == null ? null : await ReadAfterAsync(collection, sess, item.Id)), 1);
                    }
                case EMode.First:
                    item = await findFluent.FirstAsync(ct);
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }

            if (item == null) return (new EntityChangeResult<TEntity>(null, default(TEntity)), 0);

            var itemFilter = new FilterDefinitionBuilder<TEntity>().Eq(x => x.Id, item.Id);
            item = await collection.FindOneAndUpdateMaybeAsync(sess, itemFilter, update, cancellationToken: ct);

            return (new EntityChangeResult<TEntity>(item, () => ReadAfterAsync(collection, sess, item.Id)), 1);
        }, Operation.Update, cancellationToken, filter: filter, session: session);

        return response;
    }

    //Runs after the write has completed, so it must not depend on the token the caller passed for the write.
    private static async ValueTask<TEntity> ReadAfterAsync(IMongoCollection<TEntity> collection, IClientSessionHandle session, TKey id)
    {
        return await collection.FindMaybe(session, Builders<TEntity>.Filter.Where(x => x.Id.Equals(id))).SingleAsync(CancellationToken.None);
    }

    public virtual async Task<long> UpdateManyAsync(Expression<Func<TEntity, bool>> predicate, UpdateDefinition<TEntity> update, IClientSessionHandle session = null, CancellationToken cancellationToken = default)
    {
        var filter = predicate != null ? Builders<TEntity>.Filter.Where(predicate) : FilterDefinition<TEntity>.Empty;
        return await ExecuteAsync(nameof(UpdateManyAsync), async (collection, sess, ct) =>
        {
            var result = await collection.UpdateManyMaybeAsync(sess, filter, update, ct);
            return (result.ModifiedCount, (int)result.ModifiedCount);
        }, Operation.Update, cancellationToken, filter: filter, session: session);
    }

    public async Task<long> UpdateManyAsync(FilterDefinition<TEntity> filter, UpdateDefinition<TEntity> update, IClientSessionHandle session = null, CancellationToken cancellationToken = default)
    {
        return await ExecuteAsync(nameof(UpdateManyAsync), async (collection, sess, ct) =>
        {
            var result = await collection.UpdateManyMaybeAsync(sess, filter, update, ct);
            return (result.ModifiedCount, (int)result.ModifiedCount);
        }, Operation.Update, cancellationToken, filter: filter, session: session);
    }

    //Delete
    public override Task<TEntity> DeleteOneAsync(TKey id, IClientSessionHandle session = null, CancellationToken cancellationToken = default)
    {
        var filter = new FilterDefinitionBuilder<TEntity>().Eq(x => x.Id, id);
        return DeleteOneAsync(filter, session: session, cancellationToken: cancellationToken);
    }

    public Task<TEntity> DeleteOneAsync(Expression<Func<TEntity, bool>> predicate, OneOption<TEntity> options = null, IClientSessionHandle session = null, CancellationToken cancellationToken = default)
    {
        var filter = predicate != null
            ? Builders<TEntity>.Filter.Where(predicate)
            : Builders<TEntity>.Filter.Empty;

        return DeleteOneAsync(filter, options, session, cancellationToken);
    }

    public async Task<TEntity> DeleteOneAsync(FilterDefinition<TEntity> filter, OneOption<TEntity> options = null, IClientSessionHandle session = null, CancellationToken cancellationToken = default)
    {
        if (filter == null) throw new ArgumentNullException(nameof(filter));

        return await ExecuteAsync(nameof(DeleteOneAsync), async (collection, sess, ct) =>
        {
            var sort = options?.Sort;
            var findFluent = collection.FindMaybe(sess, filter).Sort(sort).Limit(2);
            TEntity item;
            switch (options?.Mode)
            {
                case null:
                case EMode.SingleOrDefault:
                    item = await findFluent.SingleOrDefaultAsync(ct);
                    break;
                case EMode.Single:
                    item = await findFluent.SingleAsync(ct);
                    break;
                case EMode.FirstOrDefault:
                {
                    var opt = new FindOneAndDeleteOptions<TEntity, TEntity> { Sort = options.Sort };
                    var deletedItem = await collection.FindOneAndDeleteMaybeAsync(sess, filter, opt, ct);
                    return (deletedItem, 1);
                }
                case EMode.First:
                    item = await findFluent.FirstAsync(ct);
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }

            if (item == null) return (null, 0);

            var itemFilter = new FilterDefinitionBuilder<TEntity>().Eq(x => x.Id, item.Id);
            await collection.FindOneAndDeleteMaybeAsync(sess, itemFilter, cancellationToken: ct);
            return (item, 1);
        }, Operation.Delete, cancellationToken, filter: filter, session: session);
    }

    public async Task<long> DeleteManyAsync(Expression<Func<TEntity, bool>> predicate = null, IClientSessionHandle session = null, CancellationToken cancellationToken = default)
    {
        var filter = predicate != null ? Builders<TEntity>.Filter.Where(predicate) : FilterDefinition<TEntity>.Empty;
        return await ExecuteAsync(nameof(DeleteManyAsync), async (collection, sess, ct) =>
        {
            var item = await collection.DeleteManyMaybeAsync(sess, filter, ct);
            return (item.DeletedCount, (int)item.DeletedCount);
        }, Operation.Delete, cancellationToken, filter: filter, session: session);
    }

    public async Task<long> DeleteManyAsync(FilterDefinition<TEntity> filter, IClientSessionHandle session = null, CancellationToken cancellationToken = default)
    {
        return await ExecuteAsync(nameof(DeleteManyAsync), async (collection, sess, ct) =>
        {
            var item = await collection.DeleteManyMaybeAsync(sess, filter, ct);
            return (item.DeletedCount, (int)item.DeletedCount);
        }, Operation.Delete, cancellationToken, filter: filter, session: session);
    }

    //Other
    [Obsolete(Constants.GetCollectionObsoleteMessage)]
    public virtual IMongoCollection<TEntity> GetCollection()
    {
        //Task.Run keeps the fetch off the caller's synchronization context, which this call blocks.
        var item = Task.Run(() => FetchCollectionAsync()).GetAwaiter().GetResult();
        return item.Value;
    }

    public override async Task<T> ExecuteAsync<T>(Func<IMongoCollection<TEntity>, Task<T>> execute, Operation operation)
    {
        var response = await ExecuteAsync(nameof(ExecuteAsync), async (collection, _, _) =>
        {
            var response = await execute.Invoke(collection);
            return (response, 1);
        }, operation, CancellationToken.None);

        return response;
    }

    public override async Task<T> ExecuteAsync<T>(Func<IMongoCollection<TEntity>, CancellationToken, Task<T>> execute, Operation operation, CancellationToken cancellationToken)
    {
        var response = await ExecuteAsync(nameof(ExecuteAsync), async (collection, _, ct) =>
        {
            var response = await execute.Invoke(collection, ct);
            return (response, 1);
        }, operation, cancellationToken);

        return response;
    }

    public override IAsyncEnumerable<T> ExecuteManyAsync<T>(Func<IMongoCollection<TEntity>, CancellationToken, Task<IAsyncCursor<T>>> queryFactory, CancellationToken cancellationToken = default)
    {
        var pending = BeginInvocationInterception(nameof(ExecuteManyAsync), Operation.Read, cancellationToken);
        var stream = StreamCursorAsync(nameof(ExecuteManyAsync), queryFactory, null, null, cancellationToken);
        return pending == null ? stream : PrefixAwaitAsync(pending.Value, stream);
    }

    private async IAsyncEnumerable<T> StreamCursorAsync<T>(
        string functionName,
        Func<IMongoCollection<TEntity>, CancellationToken, Task<IAsyncCursor<T>>> queryFactory,
        Func<IMongoCollection<TEntity>, T, Task<T>> itemTransform,
        FilterDefinition<TEntity> filterForObservability,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // The enumeration point. This method is the single place a deferred read actually reaches
        // the driver, and its body does not run until the consumer calls MoveNextAsync — which is
        // exactly the timing an interceptor asking for this point wants. Fires once per stream, at
        // cursor open, not per fetched batch: MoveNextWithinLimiterAsync is a hot inner loop and
        // nothing needs per-batch granularity. Before FireCallStartEvent for the same reason as the
        // invocation point — a rejected call never touched the database.
        await RunEnumerationInterceptorsAsync(functionName, cancellationToken).ConfigureAwait(false);

        var callKey = Guid.NewGuid();
        var startAt = Stopwatch.GetTimestamp();
        var recording = GetCallRecording(debugLog: false); // this path writes no debug line
        var steps = recording.Steps ? new List<StepResponse>() : null;
        var count = 0;
        Exception exception = null;
        Func<string> filterJsonProvider = null;
        Func<CancellationToken, Task<string>> explainProvider = null;

        if (recording.Call) FireCallStartEvent(functionName, Operation.Read, callKey);
        steps?.Add(new StepResponse { Timestamp = Stopwatch.GetTimestamp(), Step = nameof(FireCallStartEvent) });

        IAsyncCursor<T> cursor = null;
        IMongoCollection<TEntity> collection;
        try
        {
            try
            {
                var setup = await OpenCursorWithinLimiterAsync(queryFactory, filterForObservability, steps, recording.Call, callKey, functionName, cancellationToken);
                cursor = setup.Cursor;
                collection = setup.Collection;
                filterJsonProvider = setup.FilterJsonProvider;
                explainProvider = setup.ExplainProvider;
            }
            catch (Exception e)
            {
                exception = e;
                HandleOperationException(functionName, e);
                throw;
            }

            while (true)
            {
                bool hasMore;
                try
                {
                    hasMore = await MoveNextWithinLimiterAsync(cursor, callKey, functionName, cancellationToken);
                }
                catch (Exception e)
                {
                    exception = e;
                    HandleOperationException(functionName, e);
                    throw;
                }

                if (!hasMore) break;

                foreach (var item in cursor.Current)
                {
                    T toYield;
                    try
                    {
                        toYield = itemTransform == null ? item : await itemTransform(collection, item);
                    }
                    catch (Exception e)
                    {
                        exception = e;
                        HandleOperationException(functionName, e);
                        throw;
                    }
                    count++;
                    yield return toYield;
                }
            }
        }
        finally
        {
            try { cursor?.Dispose(); }
            catch (Exception disposeEx)
            {
                _logger?.LogWarning(disposeEx, "Failed to dispose cursor in {functionName}.", functionName);
            }

            var endTimestamp = Stopwatch.GetTimestamp();
            var elapsed = GetElapsed(startAt, endTimestamp);
            IReadOnlyList<CallStepInfo> callSteps = [];
            if (steps != null)
            {
                steps.Add(new StepResponse { Timestamp = endTimestamp, Step = "Finalize" });
                callSteps = ToCallSteps(steps, startAt);
            }

            if (recording.Call)
                ((MongoDbServiceFactory)_mongoDbServiceFactory).OnCallEnd(this, new CallEndEventArgs(callKey, elapsed, exception, count, callSteps, filterJsonProvider, explainProvider));
        }
    }

    private async Task<(IAsyncCursor<T> Cursor, IMongoCollection<TEntity> Collection, Func<string> FilterJsonProvider, Func<CancellationToken, Task<string>> ExplainProvider)> OpenCursorWithinLimiterAsync<T>(
        Func<IMongoCollection<TEntity>, CancellationToken, Task<IAsyncCursor<T>>> queryFactory,
        FilterDefinition<TEntity> filterForObservability,
        List<StepResponse> steps,
        bool recordCall,
        Guid callKey,
        string functionName,
        CancellationToken cancellationToken)
    {
        Func<string> filterJsonProvider = null;
        Func<CancellationToken, Task<string>> explainProvider = null;

        var response = await _databaseExecutor.ExecuteAsync(async ct =>
        {
            steps?.Add(new StepResponse { Timestamp = Stopwatch.GetTimestamp(), Step = "Queue" });

            var commandMonitor = steps == null ? null : ((MongoDbServiceFactory)_mongoDbServiceFactory).CommandMonitor;

            var fetchStartTimestamp = Stopwatch.GetTimestamp();
            var fetchCollectionStep = await FetchCollectionAsync();
            AddStep(steps, fetchCollectionStep, commandMonitor, fetchStartTimestamp);
            var c = fetchCollectionStep.Value;

            if (filterForObservability != null && recordCall)
            {
                var serializer = c.DocumentSerializer;
                var registry = c.Settings.SerializerRegistry;
                filterJsonProvider = () =>
                {
                    try { return filterForObservability.Render(new RenderArgs<TEntity>(serializer, registry)).ToJson(); }
                    catch { return null; }
                };
                explainProvider = async ect =>
                {
                    try
                    {
                        var command = new BsonDocument
                        {
                            { "explain", new BsonDocument
                                {
                                    { "find", c.CollectionNamespace.CollectionName },
                                    { "filter", filterForObservability.Render(new RenderArgs<TEntity>(serializer, registry)) }
                                }
                            },
                            { "verbosity", "executionStats" }
                        };
                        var explanation = await c.Database.RunCommandAsync<BsonDocument>(command, cancellationToken: ect);
                        return explanation.ToJson(new JsonWriterSettings { Indent = true });
                    }
                    catch { return null; }
                };
            }

            FlexibleGuidSerializer.CollectionContext = ProtectedCollectionName;

            var openStartTimestamp = Stopwatch.GetTimestamp();
            var cur = await queryFactory.Invoke(c, ct);
            if (steps != null)
            {
                var openEndTimestamp = Stopwatch.GetTimestamp();
                steps.Add(new StepResponse { Timestamp = openEndTimestamp, Step = "OpenCursor", Message = FormatDriverCommands(commandMonitor, openStartTimestamp, openEndTimestamp) });
            }

            return (cur, c);
        }, _mongoDbService.GetServerKey(), _mongoDbService.GetMaxConnectionPoolSize(), BuildCallContext(callKey, functionName, Operation.Read, filterForObservability), cancellationToken);

        return (response.Result.cur, response.Result.c, filterJsonProvider, explainProvider);
    }

    private async Task<bool> MoveNextWithinLimiterAsync<T>(IAsyncCursor<T> cursor, Guid callKey, string functionName, CancellationToken cancellationToken)
    {
        var response = await _databaseExecutor.ExecuteAsync(ct => cursor.MoveNextAsync(ct), _mongoDbService.GetServerKey(), _mongoDbService.GetMaxConnectionPoolSize(), BuildCallContext(callKey, functionName, Operation.Read, null), cancellationToken);
        return response.Result;
    }

    private void HandleOperationException(string functionName, Exception e)
    {
        if (e is MongoWaitQueueFullException)
        {
            e.Data["Configuration"] = ConfigurationName ?? Constants.DefaultConfigurationName;
            e.Data["Database"] = DatabaseName;
            e.Data["Collection"] = CollectionName;
        }

        LogOperationException(functionName, e);
        InvokeAction(new ActionEventArgs.ActionData { Operation = functionName, Exception = e });
    }

    private void LogOperationException(string functionName, Exception e)
    {
        var level = GetExceptionLogLevel(e, functionName);
        if (level == LogLevel.None) return;

        _logger?.Log(level, e, $"{e.GetType().Name} {{repositoryType}}. [action: Database, operation: {functionName}]", "DiskRepository");
    }

    public override async Task DropCollectionAsync()
    {
        // Does not route through ExecuteAsync — it talks to the service directly — so it needs the
        // chain wired up explicitly. Missing it would leave the most destructive operation on the
        // collection as the one hole in the seam.
        await RunInvocationInterceptorsAsync(nameof(DropCollectionAsync), Operation.Delete, CancellationToken.None).ConfigureAwait(false);

        await DropCollectionCoreAsync();
    }

    public override async Task<bool> DropIfEmptyAsync()
    {
        await RunInvocationInterceptorsAsync(nameof(DropIfEmptyAsync), Operation.Delete, CancellationToken.None).ConfigureAwait(false);

        if (DeclaresUniqueIndex()) return false;

        var collection = await _mongoDbService.GetCollectionAsync<TEntity>(ProtectedCollectionName);
        if (!await _mongoDbService.DoesCollectionExist(ProtectedCollectionName)) return false;
        if (await collection.CountDocumentsAsync(FilterDefinition<TEntity>.Empty, new CountOptions { Limit = 1 }) != 0) return false;

        await DropCollectionCoreAsync();
        return true;
    }

    private async Task DropCollectionCoreAsync()
    {
        await _mongoDbService.DropCollectionAsync(ProtectedCollectionName);
        _initiationLibrary.ResetIndexAssured(ServerName, DatabaseName, ProtectedCollectionName);
        // Carry the resolved identity (same values used when the collection was reported) so the
        // monitor can match it in the cache and forward the drop to a central server precisely.
        ((MongoDbServiceFactory)_mongoDbServiceFactory).OnCollectionDropped(this,
            new CollectionDroppedEventArgs(_databaseContext, ConfigurationName, DatabaseName, ProtectedCollectionName));
    }

    public override IAsyncEnumerable<TEntity> GetDirtyAsync()
    {
        var pending = BeginInvocationInterception(nameof(GetDirtyAsync), Operation.Read, CancellationToken.None);
        var stream = GetDirtyIteratorAsync();
        return pending == null ? stream : PrefixAwaitAsync(pending.Value, stream);
    }

    private async IAsyncEnumerable<TEntity> GetDirtyIteratorAsync()
    {
        // Goes to the iterator rather than the public GetAsync so the scan intercepts exactly once,
        // as GetDirtyAsync, instead of reporting a second nested GetAsync at enumeration time.
        await foreach (var item in GetIteratorAsync(Builders<TEntity>.Filter.Empty, null, CancellationToken.None))
        {
            if (item.NeedsCleaning()) yield return item;
        }
    }

    public override IReadOnlyList<IndexFailure> GetFailedIndices()
    {
        return _initiationLibrary.GetFailedIndices(ServerName, DatabaseName, ProtectedCollectionName);
    }

    /// <summary>
    /// Logs an index drop/create failure and records it in the InitiationLibrary.
    /// First occurrence per (operation, indexName) in this process logs at Error
    /// with the exception attached so the root cause is captured once. Subsequent
    /// occurrences log at Warning without the exception, so OTel pipelines don't
    /// promote every retry into the AppExceptions table — Florida's #58/day noise
    /// in `Requests.md` (2026-05-13) was the motivating case.
    /// </summary>
    private void LogIndexOperationFailure(IndexFailOperation operation, string indexName, Exception exception, bool isUnique = false)
    {
        var alreadyKnown = _initiationLibrary
            .GetFailedIndices(ServerName, DatabaseName, ProtectedCollectionName)
            .Any(f => f.Operation == operation && f.Name == indexName);

        var verb = operation == IndexFailOperation.Drop ? "drop" : "create";

        if (alreadyKnown)
        {
            _logger?.LogWarning("Failed to {verb} index {indexName} in collection {collection} (retry). {message}",
                verb, indexName, ProtectedCollectionName, exception.Message);
        }
        else
        {
            _logger?.LogError(exception, "Failed to {verb} index {indexName} in collection {collection}. {message}",
                verb, indexName, ProtectedCollectionName, exception.Message);
        }

        _initiationLibrary.AddFailedInitiateIndex(ServerName, DatabaseName, ProtectedCollectionName, operation, indexName, exception.Message, isUnique);
    }

    /// <summary>
    /// Clears the <c>(operation, indexName)</c> entry from <see cref="IInitiationLibrary"/> so
    /// <c>GetFailedIndices()</c> reflects reality after a successful per-index op. Called from
    /// every successful <c>CreateOneAsync</c> / <c>DropOneAsync</c> in the index-update paths.
    /// </summary>
    private void ClearIndexFailure(IndexFailOperation operation, string indexName)
    {
        _initiationLibrary.ClearFailedIndex(ServerName, DatabaseName, ProtectedCollectionName, operation, indexName);
    }

    //private async Task<IMongoCollection<T>> GetProjectionCollectionAsync<T>()
    //{
    //    var fullName = $"{ConfigurationName ?? Constants.DefaultConfigurationName}.{DatabaseName}.{CollectionName}";

    //    if (_collectionPool.TryGetCollection<T>(fullName, out var collection)) return collection;

    //    collection = await _mongoDbService.GetCollectionAsync<T>(ProtectedCollectionName);

    //    _collectionPool.AddCollection(fullName, collection);
    //    return collection;
    //}

    internal override async Task<StepResponse<IMongoCollection<TEntity>>> FetchCollectionAsync(bool initiate = true)
    {
        var fullName = $"{ConfigurationName ?? Constants.DefaultConfigurationName}.{DatabaseName}.{CollectionName}";

        if (_collectionPool.TryGetCollection<TEntity>(fullName, out var collection))
        {
            await SetAutoFetchSizeIfNeededAsync(collection, fullName);
            return new StepResponse<IMongoCollection<TEntity>>
            {
                Timestamp = Stopwatch.GetTimestamp(),
                Value = collection,
                Step = nameof(FetchCollectionAsync),
            };
        }

        var semaphore = await AcquireFetchLockAsync(fullName);
        try
        {
            if (_collectionPool.TryGetCollection(fullName, out collection))
            {
                return new StepResponse<IMongoCollection<TEntity>>
                {
                    Timestamp = Stopwatch.GetTimestamp(),
                    Value = collection,
                    Step = nameof(FetchCollectionAsync),
                    Message = "Waited for another task to initate.",
                };
            }

            collection = await _mongoDbService.GetCollectionAsync<TEntity>(ProtectedCollectionName);

            string message = null;
            if (initiate && _initiationLibrary.ShouldInitiate(ServerName, DatabaseName, ProtectedCollectionName))
            {
                //_logger?.LogTrace($"Starting to initiate {{collection}}. [action: Database, operation: {nameof(FetchCollectionAsync)}]", ProtectedCollectionName);
                //InvokeAction(new ActionEventArgs.ActionData { Operation = nameof(FetchCollectionAsync), Message = "Starting to initiate.", Level = LogLevel.Trace });
                try
                {
                    RegisterTypes();

                    var exists = await _mongoDbService.DoesCollectionExist(ProtectedCollectionName);
                    if (exists)
                    {
                        await AssureIndex(collection);
                        await CleanAsync(collection);
                    }
                    else if (CreateCollectionStrategy == CreateStrategy.CreateOnGet)
                    {
                        collection = await _mongoDbService.CreateCollectionAsync<TEntity>(ProtectedCollectionName);
                        await AssureIndex(collection);
                    }

                    await InitAsync(collection);
                    //_logger?.LogTrace($"Initiate {{collection}} is completed. [action: Database, operation: {nameof(FetchCollectionAsync)}]", ProtectedCollectionName);
                    //InvokeAction(new ActionEventArgs.ActionData { Operation = nameof(FetchCollectionAsync), Message = "Initiation completed.", Level = LogLevel.Trace });
                }
                catch
                {
                    //NOTE: Initiation did not complete. Forget it, so that the next access retries.
                    _initiationLibrary.ResetInitiation(ServerName, DatabaseName, ProtectedCollectionName);
                    throw;
                }

                //initiateAction = InitiateAction.InitiationPerformed;
                message = "Initiated collection.";
            }
            else
            {
                //_logger?.LogTrace($"Skip initiation of {{collection}} because it has already been initiated. [action: Database, operation: {nameof(FetchCollectionAsync)}]", ProtectedCollectionName);
                //InvokeAction(new ActionEventArgs.ActionData { Operation = nameof(FetchCollectionAsync), Message = "Skip initiation because it has already been completed.", Level = LogLevel.Trace });
                //initiateAction = InitiateAction.NoAction;
            }

            if (initiate) _collectionPool.AddCollection(fullName, collection, _databaseContext == null ? null : CreateRelease(fullName));
            await SetAutoFetchSizeIfNeededAsync(collection, fullName);
            return new StepResponse<IMongoCollection<TEntity>>
            {
                Timestamp = Stopwatch.GetTimestamp(),
                Value = collection,
                Step = nameof(FetchCollectionAsync),
                Message = message
            };
        }
        finally
        {
            semaphore.Release();
        }
    }

    /// <summary>
    /// Takes the lock that lets one caller at a time fetch and initiate the collection. A sweep can drop the lock of an
    /// idle dynamic collection (#184) while a caller waits on it; that caller then holds a lock no one else takes, so it
    /// lets go and takes the current one. Without this, it and a caller on the new lock would both add the collection.
    /// </summary>
    private static async Task<SemaphoreSlim> AcquireFetchLockAsync(string fullName)
    {
        while (true)
        {
            var semaphore = _fetchLocks.GetOrAdd(fullName, _ => new SemaphoreSlim(1, 1));
            await semaphore.WaitAsync();
            if (_fetchLocks.TryGetValue(fullName, out var current) && ReferenceEquals(current, semaphore)) return semaphore;
            semaphore.Release();
        }
    }

    /// <summary>
    /// For a dynamic collection (built with a <see cref="DatabaseContext"/>), what the collection pool calls once the
    /// collection has been idle for <see cref="Configuration.DatabaseOptions.DynamicCollectionIdleTime"/> (#184). It
    /// captures values, not this instance, so the pool does not keep the collection alive.
    /// </summary>
    private Func<bool> CreateRelease(string fullName)
    {
        var collectionPool = _collectionPool;
        var initiationLibrary = _initiationLibrary;
        var serverName = ServerName;
        var databaseName = DatabaseName;
        var collectionName = ProtectedCollectionName;
        return () => Release(collectionPool, initiationLibrary, fullName, serverName, databaseName, collectionName);
    }

    /// <summary>
    /// Drops the collection's pool entry, initiation state, fetch size and fetch lock together, so the next use fetches
    /// and initiates it again, once. Runs under the fetch lock, taken without waiting: it declines while a fetch holds
    /// it, and the pool asks again at its next sweep. It also declines while the collection has recorded index
    /// failures, which the unique-index health check reads from the initiation state.
    /// </summary>
    private static bool Release(ICollectionPool collectionPool, IInitiationLibrary initiationLibrary, string fullName, string serverName, string databaseName, string collectionName)
    {
        _fetchLocks.TryGetValue(fullName, out var semaphore);
        if (semaphore != null && !semaphore.Wait(0)) return false;

        try
        {
            if (initiationLibrary.GetFailedIndices(serverName, databaseName, collectionName).Count > 0) return false;
            if (!collectionPool.TryRemoveIdle(fullName)) return false;

            initiationLibrary.ResetInitiation(serverName, databaseName, collectionName);
            _autoFetchSizeCache.TryRemove(fullName, out _);
            if (semaphore != null) _fetchLocks.TryRemove(new KeyValuePair<string, SemaphoreSlim>(fullName, semaphore));
            return true;
        }
        finally
        {
            semaphore?.Release();
        }
    }

    private async Task EnsureAutoFetchSizeAsync()
    {
        if (base.FetchSize != null || _autoFetchSize != null) return;

        var fullName = $"{ConfigurationName ?? Constants.DefaultConfigurationName}.{DatabaseName}.{CollectionName}";
        if (_autoFetchSizeCache.TryGetValue(fullName, out var cached))
        {
            _autoFetchSize = cached;
            return;
        }

        var response = await FetchCollectionAsync(false);
        await SetAutoFetchSizeIfNeededAsync(response.Value, fullName);
    }

    private async Task SetAutoFetchSizeIfNeededAsync(IMongoCollection<TEntity> collection, string fullName)
    {
        if (base.FetchSize != null || _autoFetchSize != null) return;

        if (_autoFetchSizeCache.TryGetValue(fullName, out var cached))
        {
            _autoFetchSize = cached;
            return;
        }

        int computed;
        try
        {
            var count = await collection.EstimatedDocumentCountAsync();
            if (count <= 0)
            {
                computed = AutoFetchMinimum;
            }
            else
            {
                var size = _mongoDbService.GetSize(ProtectedCollectionName, collection.Database);
                var avg = size / (double)count;
                if (avg <= 0) avg = 1;
                computed = (int)Math.Floor(AutoFetchTargetBytes / avg);
                if (computed < AutoFetchMinimum) computed = AutoFetchMinimum;
            }
        }
        catch (Exception e)
        {
            _logger?.LogDebug(e, "Failed to auto-calculate fetch size for {collection}.", ProtectedCollectionName);
            computed = AutoFetchMinimum;
        }

        _autoFetchSize = computed;
        _logger?.LogDebug("Default fetch size for {collection} is calculated to {count}.", ProtectedCollectionName, computed);
        _autoFetchSizeCache.TryAdd(fullName, computed);
    }

    internal override async Task<bool> AssureIndex(IMongoCollection<TEntity> collection, bool forceAssure = false, bool throwOnException = false)
    {
        var assureIndexMode = _mongoDbService.GetAssureIndexMode();
        if (assureIndexMode == AssureIndexMode.Disabled && !forceAssure)
        {
            _logger?.LogTrace("Assure index is disabled.");
            return false;
        }

        // When mode is Disabled but a forced restore is requested, fall back to BySchema
        // so indexes are created/restored without requiring configured names.
        var effectiveMode = assureIndexMode == AssureIndexMode.Disabled ? AssureIndexMode.BySchema : assureIndexMode;
        return await _initiationLibrary.AssureIndexAsync(ServerName, DatabaseName, ProtectedCollectionName, () => UpdateIndicesAsync(collection, effectiveMode, throwOnException), forceAssure);
    }

    internal async Task<IEnumerable<string[]>> GetIndexBlockers(IMongoCollection<TEntity> collection, string indexName)
    {
        var indices = (CoreIndices?.ToArray() ?? Array.Empty<CreateIndexModel<TEntity>>())
            .Union(Indices?.ToArray() ?? Array.Empty<CreateIndexModel<TEntity>>())
            .ToArray();

        // Try matching by explicit name first
        var index = indices.FirstOrDefault(x => x?.Options?.Name == indexName);

        // Fall back to matching by rendered key fields
        if (index == null)
        {
            var matchRenderArgs = new RenderArgs<TEntity>(
                collection.DocumentSerializer,
                collection.Settings.SerializerRegistry);

            var existingIndexDoc = (await collection.Indexes.ListAsync()).ToList()
                .FirstOrDefault(x => x.GetValue("name").AsString == indexName);

            if (existingIndexDoc != null)
            {
                var existingKeys = existingIndexDoc["key"].AsBsonDocument;
                index = indices.FirstOrDefault(x =>
                {
                    var renderedKeys = x.Keys.Render(matchRenderArgs);
                    return renderedKeys.Equals(existingKeys);
                });
            }
            else
            {
                // Index doesn't exist on the server (e.g. creation failed due to duplicates).
                // Match by the auto-generated name derived from rendered key fields.
                index = indices.FirstOrDefault(x =>
                {
                    var renderedKeys = x.Keys.Render(matchRenderArgs);
                    var autoName = string.Join("_", renderedKeys.Elements.Select(e => $"{e.Name}_{e.Value}"));
                    return autoName == indexName;
                });
            }
        }

        if (index == null || index.Options?.Unique != true)
        {
            return Array.Empty<string[]>();
        }

        var renderArgs = new RenderArgs<TEntity>(
            collection.DocumentSerializer,
            collection.Settings.SerializerRegistry);

        var keysDoc = index.Keys.Render(renderArgs);
        var keyFields = keysDoc.Names.ToArray();

        if (keyFields.Length == 0)
        {
            return Array.Empty<string[]>();
        }

        var pipeline = new List<BsonDocument>();

        if (index.Options.PartialFilterExpression != null)
        {
            var partial = index.Options.PartialFilterExpression.Render(renderArgs);
            pipeline.Add(new BsonDocument("$match", partial));
        }

        if (index.Options.Sparse == true)
        {
            var sparseMatch = new BsonDocument();
            foreach (var field in keyFields)
            {
                sparseMatch[field] = new BsonDocument("$exists", true);
            }
            pipeline.Add(new BsonDocument("$match", sparseMatch));
        }

        var groupId = new BsonDocument();
        foreach (var field in keyFields)
        {
            groupId[field] = $"${field}";
        }

        pipeline.Add(new BsonDocument("$group", new BsonDocument
    {
        { "_id", groupId },
        { "count", new BsonDocument("$sum", 1) },
        { "ids", new BsonDocument("$push", "$_id") }
    }));

        pipeline.Add(new BsonDocument("$match", new BsonDocument
    {
        { "count", new BsonDocument("$gt", 1) }
    }));

        pipeline.Add(new BsonDocument("$project", new BsonDocument
    {
        { "_id", 0 },
        { "ids", 1 }
    }));

        var results = await collection.Aggregate<BsonDocument>(pipeline).ToListAsync();

        static string ToIdString(BsonValue id)
        {
            if (id == null || id.IsBsonNull) { return string.Empty; }
            if (id.IsObjectId) { return id.AsObjectId.ToString(); }
            if (id.IsString) { return id.AsString; }
            if (id.IsGuid) { return id.AsGuid.ToString(); }
            return id.ToString();
        }

        var blockers = new List<string[]>();

        foreach (var doc in results)
        {
            if (!doc.TryGetValue("ids", out var idsValue) || !idsValue.IsBsonArray) { continue; }

            var ids = idsValue.AsBsonArray
                .Select(ToIdString)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .ToArray();

            if (ids.Length > 0)
            {
                blockers.Add(ids);
            }
        }

        return blockers;

        //throw new NotImplementedException();
    }

    internal override async Task<(int Before, int After)> DropIndex(IMongoCollection<TEntity> collection)
    {
        var before = (await collection.Indexes.ListAsync())
            .ToList()
            .Select(x => x.GetValue("name").AsString)
            .Count(x => !x.StartsWith("_id_"));

        var defined = (CoreIndices ?? []).Concat(Indices ?? []).Select(IndexMetaConverter.ConvertToMetaPublic).ToArray();
        var undeclared = UndeclaredIndexNames(await MongoDbService.BuildIndicesModel(collection), defined);

        foreach (var indexName in undeclared)
        {
            await collection.Indexes.DropOneAsync(indexName);
            _logger?.LogWarning("Index {indexName} was dropped in collection {collection} because it is not declared in code.", indexName, ProtectedCollectionName);
        }

        var fingerprint = new CollectionFingerprint
        {
            ConfigurationName = ConfigurationName ?? _mongoDbService.GetConfigurationName(),
            CollectionName = ProtectedCollectionName,
            DatabaseName = DatabaseName
        };
        ((MongoDbServiceFactory)_mongoDbServiceFactory).OnIndexUpdatedEvent(this, new IndexUpdatedEventArgs(fingerprint));

        var after = (await collection.Indexes.ListAsync())
            .ToList()
            .Select(x => x.GetValue("name").AsString)
            .Count(x => !x.StartsWith("_id_"));

        return (before, after);
    }

    internal override async Task CleanAsync(IMongoCollection<TEntity> collection)
    {
        if (!CleanOnStartup) return;

        if (!AutoClean)
        {
            _logger?.LogWarning($"Both CleanOnStartup and AutoClean for collection {{collectionName}} has to be true for cleaning to run on startup. [action: Database, operation: {nameof(CleanAsync)}]", ProtectedCollectionName);
            InvokeAction(new ActionEventArgs.ActionData { Operation = nameof(CleanAsync), Message = "Both CleanOnStartup and AutoClean for has to be true for cleaning to run on startup.", Level = LogLevel.Warning });
            return;
        }

        var sw = new Stopwatch();
        sw.Start();

        var filter = Builders<TEntity>.Filter.Empty;

        try
        {
            _logger?.LogTrace($"Starting to clean in collection {{collection}} in {{repositoryType}}. [action: Database, operation: {nameof(CleanAsync)}]", ProtectedCollectionName, "DiskRepository");

            using var cursor = await FindAsync(collection, filter, CancellationToken.None, null);
            var allItems = await cursor.ToListAsync();
            var items = allItems.Where(x => x.NeedsCleaning());
            var totalCount = allItems.Count;
            var count = 0;
            foreach (var item in items)
            {
                count++;
                await CleanEntityAsync(collection, item);
            }

            sw.Stop();
            if (count == 0)
            {
                _logger?.LogTrace($"Nothing to clean in collection {{collection}} in {{repositoryType}}. [action: Database, operation: {nameof(CleanAsync)}]", ProtectedCollectionName, "DiskRepository");
                InvokeAction(new ActionEventArgs.ActionData { Operation = nameof(CleanAsync), Message = "Nothing to clean.", Level = LogLevel.Trace });
            }
            else
            {
                _logger?.LogInformation($"Cleaned {{count}} of {{totalCount}} took {{elapsed}} ms in collection {{collection}} in {{repositoryType}}. [action: Database, operation: {nameof(CleanAsync)}]", count, totalCount, sw.Elapsed.TotalMilliseconds, ProtectedCollectionName, "DiskRepository");
                InvokeAction(new ActionEventArgs.ActionData { Operation = nameof(CleanAsync), Message = "Cleaned completed.", ItemCount = count, Elapsed = sw.Elapsed });
            }
        }
        catch (FormatException)
        {
            _logger?.LogError("Failed to clean collection {collection} in {repositoryType}.", ProtectedCollectionName, "DiskRepository");
        }
    }

    internal override async Task<CleanInfo> CleanCollectionAsync(IMongoCollection<TEntity> collection, bool cleanGuids)
    {
        var sw = Stopwatch.StartNew();
        var filter = Builders<TEntity>.Filter.Empty;

        _logger?.LogInformation($"Starting collection clean (cleanGuids: {{cleanGuids}}) in collection {{collection}}. [action: Database, operation: {nameof(CleanCollectionAsync)}]", cleanGuids, ProtectedCollectionName);

        using var cursor = await FindAsync(collection, filter, CancellationToken.None, null);
        var allItems = await cursor.ToListAsync();
        var count = 0;

        foreach (var item in allItems)
        {
            if (cleanGuids || item.NeedsCleaning())
            {
                var replaceFilter = Builders<TEntity>.Filter.Eq(x => x.Id, item.Id);
                await collection.FindOneAndReplaceAsync(replaceFilter, item);
                count++;
            }
        }

        sw.Stop();

        var fingerprint = SchemaFingerprint.Generate(typeof(TEntity));
        var cleanInfo = new CleanInfo
        {
            SchemaFingerprint = fingerprint,
            CleanedAt = DateTime.UtcNow,
            DocumentsCleaned = count
        };

        await StoreCleanMarkerAsync(collection, cleanInfo);

        _logger?.LogInformation($"Collection clean completed: {{count}} of {{totalCount}} documents cleaned in {{elapsed}} ms in collection {{collection}}. [action: Database, operation: {nameof(CleanCollectionAsync)}]", count, allItems.Count, sw.Elapsed.TotalMilliseconds, ProtectedCollectionName);
        InvokeAction(new ActionEventArgs.ActionData { Operation = nameof(CleanCollectionAsync), Message = "Collection clean completed.", ItemCount = count, Elapsed = sw.Elapsed });

        return cleanInfo;
    }

    internal override async Task<CleanInfo> GetCleanInfoAsync()
    {
        var fetchCollectionStep = await FetchCollectionAsync();
        var collection = fetchCollectionStep.Value;
        return await ReadCleanMarkerAsync(collection);
    }

    private async Task StoreCleanMarkerAsync(IMongoCollection<TEntity> collection, CleanInfo cleanInfo)
    {
        var cleanCollection = collection.Database.GetCollection<BsonDocument>("_clean");
        var collectionName = collection.CollectionNamespace.CollectionName;
        var marker = new BsonDocument
        {
            { "_id", collectionName },
            { "SchemaFingerprint", cleanInfo.SchemaFingerprint },
            { "CleanedAt", cleanInfo.CleanedAt },
            { "DocumentsCleaned", cleanInfo.DocumentsCleaned }
        };

        var filter = new BsonDocument("_id", collectionName);
        await cleanCollection.ReplaceOneAsync(filter, marker, new ReplaceOptions { IsUpsert = true });
    }

    private static async Task<CleanInfo> ReadCleanMarkerAsync(IMongoCollection<TEntity> collection)
    {
        var cleanCollection = collection.Database.GetCollection<BsonDocument>("_clean");
        var collectionName = collection.CollectionNamespace.CollectionName;
        var filter = new BsonDocument("_id", collectionName);
        var doc = await cleanCollection.Find(filter).SingleOrDefaultAsync();
        if (doc == null) return null;

        return new CleanInfo
        {
            SchemaFingerprint = doc.GetValue("SchemaFingerprint", "").AsString,
            CleanedAt = doc.GetValue("CleanedAt", DateTime.MinValue).ToUniversalTime(),
            DocumentsCleaned = doc.GetValue("DocumentsCleaned", 0).AsInt32
        };
    }

    internal override async Task<bool> AssureMissingUniqueIndexAsync()
    {
        if (!DeclaresUniqueIndex()) return false;
        if (await _mongoDbService.DoesCollectionExist(ProtectedCollectionName)) return false;

        var collection = (await FetchCollectionAsync()).Value;
        return await AssureIndex(collection);
    }

    private bool DeclaresUniqueIndex()
    {
        return (CoreIndices ?? []).Concat(Indices ?? []).Any(x => x?.Options?.Unique == true);
    }

    private static bool SameSchema(IndexMeta a, IndexMeta b)
    {
        return a.IsUnique == b.IsUnique && a.Fields.SequenceEqual(b.Fields);
    }

    private static string[] UndeclaredIndexNames(IEnumerable<IndexMeta> existing, IndexMeta[] defined)
    {
        return existing
            .Where(x => !x.Name.StartsWith("_id_"))
            .Where(x => defined.All(d => !SameSchema(d, x)))
            .Select(x => x.Name)
            .ToArray();
    }

    private async Task UpdateIndicesAsync(IMongoCollection<TEntity> collection, AssureIndexMode assureIndexMode, bool throwOnException)
    {
        switch (assureIndexMode)
        {
            case AssureIndexMode.ByName:
                await UpdateIndicesByNameAsync(collection, throwOnException);
                break;
            case AssureIndexMode.BySchema:
                await UpdateIndicesBySchemaAsync(collection, throwOnException);
                break;
            case AssureIndexMode.DropCreate:
                await UpdateIndicesByDropCreateAsync(collection, throwOnException);
                break;
            case AssureIndexMode.Disabled:
                return;
            default:
                throw new ArgumentOutOfRangeException(nameof(assureIndexMode), assureIndexMode, null);
        }
    }

    #region Update Indices

    private async Task UpdateIndicesByNameAsync(IMongoCollection<TEntity> collection, bool throwOnException)
    {
        var indices = (CoreIndices?.ToArray() ?? []).Union(Indices?.ToArray() ?? []).ToArray();

        var firstInvalid = indices.GroupBy(x => x.Options.Name).FirstOrDefault(x => x.Count() > 1);
        if (firstInvalid != null) throw new InvalidOperationException($"Indices can only be defined once with the same name. Index {firstInvalid.First().Options.Name} has been defined {firstInvalid.Count()} times for collection {ProtectedCollectionName}.");

        if (indices.Any(x => string.IsNullOrEmpty(x.Options.Name))) throw new InvalidOperationException("Indices needs to have a name.");

        var allExistingIndexNames = (await collection.Indexes.ListAsync()).ToList()
            .Select(x => x.GetValue("name").AsString)
            .ToArray();
        var existingIndexNames = allExistingIndexNames
            .Where(x => !x.StartsWith("_id_"))
            .ToArray();

        _logger?.LogDebug("Assure index for collection {collection} with {count} documents.", ProtectedCollectionName, await collection.CountDocumentsAsync(x => true));
        _logger?.LogTrace("All existing indices in collection {collection}: {indices}.", ProtectedCollectionName, string.Join(", ", allExistingIndexNames));
        _logger?.LogDebug("Existing, non system, indices in collection {collection}: {indices}.", ProtectedCollectionName, string.Join(", ", existingIndexNames));
        _logger?.LogDebug("Defined indices for collection {collection}: {indices}.", ProtectedCollectionName, string.Join(", ", indices.Select(x => x.Options.Name)));

        var hasChanged = false;
        Exception firstFailure = null;

        //NOTE: Drop indexes not in list
        foreach (var indexName in existingIndexNames)
        {
            if (indices.All(x => x.Options.Name != indexName))
            {
                try
                {
                    _logger?.LogDebug("Index {indexName} will be dropped in collection {collection}.", indexName, ProtectedCollectionName);
                    await collection.Indexes.DropOneAsync(indexName);
                    _logger?.LogInformation("Index {indexName} was dropped in collection {collection}.", indexName, ProtectedCollectionName);
                    ClearIndexFailure(IndexFailOperation.Drop, indexName);
                    hasChanged = true;
                }
                catch (Exception e)
                {
                    LogIndexOperationFailure(IndexFailOperation.Drop, indexName, e);
                    if (throwOnException) firstFailure ??= e;
                }
            }
        }

        //NOTE: Create indexes in the list
        foreach (var index in indices)
        {
            if (existingIndexNames.All(x => index.Options.Name != x))
            {
                try
                {
                    _logger?.LogDebug("Index {indexName} will be created in collection {collection}.", index.Options.Name, ProtectedCollectionName);
                    var message = await collection.Indexes.CreateOneAsync(index);
                    _logger?.LogInformation("Index {indexName} was created in collection {collection}. {message}", index.Options.Name, ProtectedCollectionName, message);
                    ClearIndexFailure(IndexFailOperation.Create, index.Options.Name);
                    hasChanged = true;
                }
                catch (Exception e)
                {
                    LogIndexOperationFailure(IndexFailOperation.Create, index.Options.Name, e, index.Options.Unique == true);
                    if (throwOnException) firstFailure ??= e;
                }
            }
        }

        if (hasChanged)
        {
            var fingerprint = new CollectionFingerprint
            {
                ConfigurationName = ConfigurationName ?? _mongoDbService.GetConfigurationName(),
                CollectionName = ProtectedCollectionName,
                DatabaseName = DatabaseName
            };
            ((MongoDbServiceFactory)_mongoDbServiceFactory).OnIndexUpdatedEvent(this, new IndexUpdatedEventArgs(fingerprint));
        }

        RethrowFirstFailure(firstFailure);
    }

    private async Task UpdateIndicesBySchemaAsync(IMongoCollection<TEntity> collection, bool throwOnException)
    {
        var indices = (CoreIndices?.ToArray() ?? []).Union(Indices?.ToArray() ?? []).ToArray();

        // Validate up front: two defined indexes with the same explicit name would cause the
        // second CreateOneAsync to fail mid-loop. Mirrors the check in UpdateIndicesByNameAsync.
        var firstDuplicateName = indices
            .Where(x => !string.IsNullOrEmpty(x.Options.Name))
            .GroupBy(x => x.Options.Name)
            .FirstOrDefault(x => x.Count() > 1);
        if (firstDuplicateName != null)
            throw new InvalidOperationException($"Indices can only be defined once with the same name. Index {firstDuplicateName.Key} has been defined {firstDuplicateName.Count()} times for collection {ProtectedCollectionName}.");

        var existingIndiceModel = (await MongoDbService.BuildIndicesModel(collection))
            .Where(x => !x.Name.StartsWith("_id_"))
            .ToArray();

        // Build defined metas in lock-step with `indices` so we can pair each CreateIndexModel
        // with its computed IndexMeta by index. Using `BuildIndexMetas()` here would risk an
        // ordering mismatch (it has its own enumeration logic).
        var definedIndiceModel = indices.Select(IndexMetaConverter.ConvertToMetaPublic).ToArray();

        // Warn about same-schema duplicates — typically a copy-paste error since only one ends up applied.
        for (var i = 0; i < definedIndiceModel.Length; i++)
        {
            for (var j = i + 1; j < definedIndiceModel.Length; j++)
            {
                if (SameSchema(definedIndiceModel[i], definedIndiceModel[j]))
                {
                    _logger?.LogWarning("Indices {left} and {right} for collection {collection} have identical schema (same fields and uniqueness). Only one will be applied.", definedIndiceModel[i].Name, definedIndiceModel[j].Name, ProtectedCollectionName);
                }
            }
        }

        var hasChanged = false;
        Exception firstFailure = null;

        //NOTE: Drop indexes not in list
        foreach (var indexName in UndeclaredIndexNames(existingIndiceModel, definedIndiceModel))
        {
            try
            {
                _logger?.LogDebug("Index {indexName} will be dropped in collection {collection}.", indexName, ProtectedCollectionName);
                await collection.Indexes.DropOneAsync(indexName);
                _logger?.LogInformation("Index {indexName} was dropped in collection {collection}.", indexName, ProtectedCollectionName);
                ClearIndexFailure(IndexFailOperation.Drop, indexName);
                hasChanged = true;
            }
            catch (Exception e)
            {
                LogIndexOperationFailure(IndexFailOperation.Drop, indexName, e);
                if (throwOnException) firstFailure ??= e;
            }
        }

        //NOTE: Create indexes in the list
        for (var i = 0; i < indices.Length; i++)
        {
            var indexModel = indices[i];
            var definedMeta = definedIndiceModel[i];

            if (existingIndiceModel.All(x => !SameSchema(x, definedMeta)))
            {
                try
                {
                    _logger?.LogDebug("Index {indexName} will be created in collection {collection}.", definedMeta.Name, ProtectedCollectionName);
                    var message = await collection.Indexes.CreateOneAsync(indexModel);
                    _logger?.LogInformation("Index {indexName} was created in collection {collection}. {message}", definedMeta.Name, ProtectedCollectionName, message);
                    ClearIndexFailure(IndexFailOperation.Create, definedMeta.Name);
                    hasChanged = true;
                }
                catch (Exception e)
                {
                    LogIndexOperationFailure(IndexFailOperation.Create, definedMeta.Name, e, definedMeta.IsUnique);
                    if (throwOnException) firstFailure ??= e;
                }
            }
        }

        if (hasChanged)
        {
            var fingerprint = new CollectionFingerprint
            {
                ConfigurationName = ConfigurationName ?? _mongoDbService.GetConfigurationName(),
                CollectionName = ProtectedCollectionName,
                DatabaseName = DatabaseName
            };
            ((MongoDbServiceFactory)_mongoDbServiceFactory).OnIndexUpdatedEvent(this, new IndexUpdatedEventArgs(fingerprint));
        }

        RethrowFirstFailure(firstFailure);
    }

    private async Task UpdateIndicesByDropCreateAsync(IMongoCollection<TEntity> collection, bool throwOnException)
    {
        var indices = (CoreIndices?.ToArray() ?? []).Union(Indices?.ToArray() ?? []).ToArray();

        // Validate up front: two defined indexes with the same explicit name would cause the
        // second CreateOneAsync to fail mid-loop. Mirrors the check in UpdateIndicesByNameAsync.
        var firstDuplicateName = indices
            .Where(x => !string.IsNullOrEmpty(x.Options.Name))
            .GroupBy(x => x.Options.Name)
            .FirstOrDefault(x => x.Count() > 1);
        if (firstDuplicateName != null)
            throw new InvalidOperationException($"Indices can only be defined once with the same name. Index {firstDuplicateName.Key} has been defined {firstDuplicateName.Count()} times for collection {ProtectedCollectionName}.");

        var allExistingIndexNames = (await collection.Indexes.ListAsync()).ToList()
            .Select(x => x.GetValue("name").AsString)
            .ToArray();
        var existingIndexNames = allExistingIndexNames
            .Where(x => !x.StartsWith("_id_"))
            .ToArray();

        Exception firstFailure = null;

        //NOTE: Drop indexes not in list
        foreach (var indexName in existingIndexNames)
        {
            try
            {
                _logger?.LogDebug("Index {indexName} will be dropped in collection {collection}.", indexName, ProtectedCollectionName);
                await collection.Indexes.DropOneAsync(indexName);
                _logger?.LogInformation("Index {indexName} was dropped in collection {collection}.", indexName, ProtectedCollectionName);
            }
            catch (Exception e)
            {
                LogIndexOperationFailure(IndexFailOperation.Drop, indexName, e);
                if (throwOnException) firstFailure ??= e;
            }
        }

        //NOTE: Create indexes in the list
        foreach (var index in indices)
        {
            try
            {
                _logger?.LogDebug("Index {indexName} will be created in collection {collection}.", index.Options.Name, ProtectedCollectionName);
                var message = await collection.Indexes.CreateOneAsync(index);
                _logger?.LogInformation("Index {indexName} was created in collection {collection}. {message}", index.Options.Name, ProtectedCollectionName, message);
                ClearIndexFailure(IndexFailOperation.Create, index.Options.Name);
            }
            catch (Exception e)
            {
                LogIndexOperationFailure(IndexFailOperation.Create, index.Options.Name, e, index.Options.Unique == true);
                if (throwOnException) firstFailure ??= e;
            }
        }

        var fingerprint = new CollectionFingerprint
        {
            ConfigurationName = ConfigurationName ?? _mongoDbService.GetConfigurationName(),
            CollectionName = ProtectedCollectionName,
            DatabaseName = DatabaseName
        };
        ((MongoDbServiceFactory)_mongoDbServiceFactory).OnIndexUpdatedEvent(this, new IndexUpdatedEventArgs(fingerprint));

        RethrowFirstFailure(firstFailure);
    }

    private static void RethrowFirstFailure(Exception firstFailure)
    {
        if (firstFailure != null) ExceptionDispatchInfo.Capture(firstFailure).Throw();
    }

    #endregion

    private async IAsyncEnumerable<TEntity> BuildList(IMongoCollection<TEntity> collection, IAsyncCursor<TEntity> cursor, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (await cursor.MoveNextAsync(cancellationToken))
        {
            foreach (var current in cursor.Current)
            {
                yield return await CleanEntityAsync(collection, current);
            }
        }
    }

    private async Task<T> CleanEntityAsync<T>(IMongoCollection<T> collection, T item) where T : TEntity
    {
        if (item == null) return null;

        if (item.NeedsCleaning())
        {
            if (AutoClean)
            {
                var filter = Builders<T>.Filter.Eq(x => x.Id, item.Id);
                await collection.FindOneAndReplaceAsync(filter, item);
                _logger?.LogInformation($"Entity {{id}} of type {{entityType}} in collection {{collection}} has been cleaned. [action: Database, operation: {nameof(CleanEntityAsync)}]", item.Id, typeof(TEntity), ProtectedCollectionName);
                InvokeAction(new ActionEventArgs.ActionData { Operation = nameof(CleanEntityAsync), Message = "Entity cleaned.", Data = new Dictionary<string, object> { { "id", item.Id } } });
            }
            else
            {
                _logger?.LogWarning($"Entity {{id}} of type {{entityType}} in collection {{collection}} needs cleaning. [action: Database, operation: {nameof(CleanEntityAsync)}]", item.Id, typeof(TEntity), ProtectedCollectionName);
                InvokeAction(new ActionEventArgs.ActionData { Operation = nameof(CleanEntityAsync), Message = "Entity needs cleaning.", Level = LogLevel.Warning, Data = new Dictionary<string, object> { { "id", item.Id } } });
            }
        }

        return item;
    }

    private async Task<IAsyncCursor<TEntity>> FindAsync(IMongoCollection<TEntity> collection, FilterDefinition<TEntity> filter, CancellationToken cancellationToken, FindOptions<TEntity, TEntity> options)
    {
        IAsyncCursor<TEntity> cursor;
        try
        {
            cursor = await collection.FindAsync(filter ?? FilterDefinition<TEntity>.Empty, options, cancellationToken);
        }
        catch (Exception e)
        {
            LogOperationException(nameof(FindAsync), e);
            InvokeAction(new ActionEventArgs.ActionData { Operation = nameof(FindAsync), Exception = e });
            throw;
        }

        return cursor;
    }

    //NOTE: A collation also changes how the filter compares strings (strength 1 or 2 ignores case), so the count behind
    //TotalCount must use the same one as the page, or the two disagree.
    private static CountOptions BuildCountOptions(Options<TEntity> options)
    {
        return options?.Collation == null ? null : new CountOptions { Collation = options.Collation };
    }

    private static FindOptions<TEntity, TEntity> BuildOptions(Options<TEntity> options)
    {
        FindOptions<TEntity, TEntity> o = null;
        if (options != null)
        {
            o = new FindOptions<TEntity, TEntity>
            {
                Sort = options.Sort,
                Collation = options.Collation,
                Limit = options.Limit,
                Skip = options.Skip
            };

            if (options.Projection != null)
            {
                o.Projection = options.Projection;
            }
        }

        return o;
    }

    private void RegisterTypes()
    {
        if ((typeof(TEntity).IsInterface || typeof(TEntity).IsAbstract) && (Types == null || !Types.Any()))
        {
            var kind = typeof(TEntity).IsInterface ? "an interface" : "an abstract class";
            var n = this is GenericDiskRepositoryCollection<TEntity, TKey> g
                ? g.GetProxy().GetType().Name
                : GetType().Name;
            throw new InvalidOperationException($"Types has to be provided since '{typeof(TEntity).Name}' it is {kind}. Do this by overriding the the Types property in '{n}' and provide the requested type.");
        }

        foreach (var type in Types ?? Array.Empty<Type>())
        {
            if (!BsonClassMap.IsClassMapRegistered(type))
            {
                var cm = new BsonClassMap(type);
                cm.AutoMap();
                BsonClassMap.RegisterClassMap(cm);
            }
        }
    }

    private static TimeSpan GetElapsed(long from, long to)
    {
        return TimeSpan.FromSeconds((to - from) / (double)Stopwatch.Frequency);
    }

    private static string FormatDriverCommands(ICommandMonitorService commandMonitor, long sinceTimestamp, long untilTimestamp)
    {
        var commands = commandMonitor?.TakeSince(sinceTimestamp);
        if (commands == null || commands.Length == 0) return null;

        var stepDuration = GetElapsed(sinceTimestamp, untilTimestamp);
        var driverTotal = TimeSpan.FromTicks(commands.Sum(c => c.Duration.Ticks));
        var overhead = stepDuration - driverTotal;

        var parts = commands.Select(c =>
            $"{c.CommandName} {c.Duration.TotalMilliseconds:N2}ms{(c.Failed ? " FAILED" : "")}");

        return commands.Length == 1
            ? $"Driver: {string.Join(", ", parts)} | Other: {overhead.TotalMilliseconds:N2}ms"
            : $"Driver ({commands.Length}): {string.Join(", ", parts)} | Other: {overhead.TotalMilliseconds:N2}ms";
    }

    private static ProjectionDefinition<TEntity, T> BuildProjection<T>()
    {
        var props = typeof(T).GetProperties();

        var projections = props
            .Select(p => Builders<TEntity>.Projection.Include(p.Name));

        return Builders<TEntity>.Projection.Combine(projections);
    }
}

public abstract class DiskRepositoryCollectionBase<TEntity> : DiskRepositoryCollectionBase<TEntity, ObjectId>
    where TEntity : EntityBase
{
    protected DiskRepositoryCollectionBase(IMongoDbServiceFactory mongoDbServiceFactory, ILogger logger = null, DatabaseContext databaseContext = null)
        : base(mongoDbServiceFactory, logger, databaseContext)
    {
    }
}
