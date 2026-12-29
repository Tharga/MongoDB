using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using MongoDB.Driver.Core.Configuration;
using Tharga.MongoDB.Interception;
using Tharga.MongoDB.Internals;

namespace Tharga.MongoDB.Configuration;

/// <summary>
/// All database options are optional.
/// </summary>
public record DatabaseOptions
{
    internal List<Assembly> _extraAssemblies = new ();
    internal List<CollectionInterceptorRegistration> _collectionInterceptors = new ();
    internal List<Action<ClusterBuilder>> _clusterConfigurators = new ();

    /// <summary>
    /// The name of the connection string that will be used to read from appsettings.json or from ConnectionStringLoader.
    /// If not provided 'Default' will be used.
    /// </summary>
    public string DefaultConfigurationName { get; set; } = Constants.DefaultConfigurationName;

    /// <summary>
    /// This function can be provided to dynamically provide a connection string for a specific configuration.
    /// If it is not assigned or returns null, the configuration will be read from IConfiguration.
    /// </summary>
    public Func<ConfigurationName, IServiceProvider, Task<ConnectionString>> ConnectionStringLoader { get; set; }

    /// <summary>
    /// Optional override for <c>MaxPoolSize</c>, applied per configuration name to the connection URL
    /// <b>before</b> the <c>MongoClient</c> is created — so both the MongoDB driver and the execute
    /// limiter see the same value, and configurations on the same cluster with different pool sizes
    /// get their own <c>MongoClient</c> (the effective pool size is part of the client cache key).
    /// <para>
    /// Parameters: the service provider, the configuration name (e.g. <c>"Aggregator"</c>), and the
    /// <c>MaxPoolSize</c> already present in the connection string (or the driver default of 100 if
    /// absent). Return the pool size to use.
    /// </para>
    /// <code>
    /// o.MaxPoolSizeOverride = (sp, name, csPoolSize) => name switch
    /// {
    ///     "Aggregator"  => Task.FromResult(500),
    ///     "Integration" => Task.FromResult(50),
    ///     _             => Task.FromResult(csPoolSize) // pass through if unknown
    /// };
    /// </code>
    /// </summary>
    public Func<IServiceProvider, string, int, Task<int>> MaxPoolSizeOverride { get; set; }

    /// <summary>
    /// If true, all classes inheriting from IRepository will be registered. This value is default true.
    /// Use IServiceCollection to register repositories manually.
    /// </summary>
    public bool AutoRegisterRepositories { get; set; } = Constants.AutoRegisterRepositoriesDefault;

    /// <summary>
    /// If true, all classes inheriting from IRepositoryCollection will be registered. This value is default true.
    /// Use 'RegisterCollections' in 'DatabaseOptions' to register repositories manually.
    /// </summary>
    public bool AutoRegisterCollections { get; set; } = Constants.AutoRegisterCollectionsDefault;

    /// <summary>
    /// Provide manual registration of collections.
    /// </summary>
    public IEnumerable<CollectionType> RegisterCollections { get; set; }

    /// <summary>
    /// Override the list of assemblies scanned for automatic registration of IRepository and IRepositoryCollection.
    /// By default, only assemblies whose name starts with the same prefix as the entry-point assembly are scanned.
    /// Assemblies from external NuGet packages are NOT included by default — use <see cref="AddAutoRegistrationAssembly"/>
    /// to add them without replacing the default scan.
    /// </summary>
    public IEnumerable<Assembly> AutoRegistrationAssemblies { get; set; }

    /// <summary>
    /// Add additional assemblies for auto registration of IRepository and IRepositoryCollection.
    /// </summary>
    /// <param name="assembly"></param>
    public void AddAutoRegistrationAssembly(Assembly assembly)
    {
        _extraAssemblies.Add(assembly);
    }

    /// <summary>
    /// Event triggered on database actions performed on disk.
    /// </summary>
    public Action<ActionEventArgs> ActionEvent { get; set; }

    /// <summary>
    /// Register a pre-call interceptor, resolved from DI. Interceptors run in registration order
    /// before every operation that reaches the driver, and any one of them can reject the call.
    /// <para>
    /// The type is registered as a singleton unless the consumer has already registered it, so an
    /// interceptor with its own dependencies can be wired up normally beforehand.
    /// </para>
    /// <code>
    /// o.AddCollectionInterceptor&lt;TeamAccessInterceptor&gt;();
    /// </code>
    /// </summary>
    /// <typeparam name="T">The interceptor type.</typeparam>
    public void AddCollectionInterceptor<T>()
        where T : ICollectionInterceptor
    {
        _collectionInterceptors.Add(new CollectionInterceptorRegistration { Type = typeof(T) });
    }

    /// <summary>
    /// Register an already-constructed pre-call interceptor. Use the generic overload instead when
    /// the interceptor has dependencies to resolve.
    /// </summary>
    /// <param name="interceptor">The interceptor instance.</param>
    public void AddCollectionInterceptor(ICollectionInterceptor interceptor)
    {
        if (interceptor == null) throw new ArgumentNullException(nameof(interceptor));
        _collectionInterceptors.Add(new CollectionInterceptorRegistration { Instance = interceptor });
    }

    /// <summary>
    /// Append a callback that configures the driver's <see cref="ClusterBuilder"/> when a
    /// <c>MongoClient</c> is created, giving access to the full driver event stream — for example to attach
    /// a third-party <c>IEventSubscriber</c>.
    /// <para>
    /// Callbacks are <b>additive</b>: the built-in command and connection-pool subscriptions are applied
    /// first, then each registered callback in registration order, so a consumer hook cannot disable the
    /// monitor. Call this more than once to register several.
    /// </para>
    /// <para>
    /// Note that <see cref="MonitorOptions.EnableActivitySource"/> already emits dependency spans; attaching
    /// another activity-producing subscriber here without turning that off yields duplicate spans.
    /// </para>
    /// <code>
    /// o.ConfigureCluster(cb =&gt; cb.Subscribe(new MySubscriber()));
    /// </code>
    /// </summary>
    /// <param name="configure">The callback applied to the cluster builder.</param>
    public void ConfigureCluster(Action<ClusterBuilder> configure)
    {
        if (configure == null) throw new ArgumentNullException(nameof(configure));
        _clusterConfigurators.Add(configure);
    }

    /// <summary>
    /// When provided this will override values in appsettings.json.
    /// Values in 'Configurations' will be used if they exist, otherwise the values in root will be used.
    /// Configuration order:
    /// 1. Named values from Configurations.
    /// 2. Values from the root in Configuration.
    /// 3. Named values from MongoDB-section in appsettings.json.
    /// 4. Values from the root in MongoDB-section in appsettings.json.
    /// 5. Default values.
    /// </summary>
    public Func<IServiceProvider, Task<MongoDbConfigurationTree>> ConfigurationLoader { get; set; }

    /// <summary>
    /// Controls how Guid values are stored in MongoDB.
    /// Standard (RFC 4122) is the default. Use CSharpLegacy only when working with existing legacy data.
    /// Individual properties can override this with [FlexibleGuid(GuidStorageFormat.X)].
    /// </summary>
    public GuidStorageFormat GuidStorageFormat { get; set; } = GuidStorageFormat.Standard;

    /// <summary>
    /// What happens when a document holds a field the entity class does not know.
    /// Throw (the default) fails the read. Warn reads the document, logs each unknown field once per entity type
    /// and field at Warning, and keeps the fields on the entity so a write-back does not drop them; use it when a
    /// newer version of the application may write fields an older one still serving does not know, as during a
    /// rolling deploy. Applies to the whole process: the check runs while the driver deserializes a document,
    /// where no connection or collection is known.
    /// </summary>
    public UnknownFieldHandling UnknownFieldHandling { get; set; } = UnknownFieldHandling.Throw;

    /// <summary>
    /// Enable or disable the assurance of incexes.
    /// By default, indexes are assured.
    /// </summary>
    public AssureIndexMode AssureIndex { get; set; } = AssureIndexMode.ByName;

    /// <summary>
    /// When <c>true</c>, every registered collection has its indexes assured during
    /// <c>UseMongoDB</c> at startup instead of waiting for the first access to each
    /// collection. Failures during the startup pass are logged and recorded in the
    /// in-process initiation state — they never throw, so the host always starts.
    /// Default <c>false</c> (lazy first-access assurance).
    /// </summary>
    public bool AssureIndexAtStartup { get; set; }

    /// <summary>
    /// When non-null, registers a small background service that wakes on this cadence
    /// and re-attempts any index whose creation has previously failed. The service is
    /// idle in the steady state — ticks where no collection has a failed index return
    /// immediately, so a healthy app pays no cost. Set to <c>null</c> to disable
    /// (consumers with their own auditor or those who prefer strict "operator-explicit"
    /// recovery via <c>RestoreIndexAsync</c>). Default <c>TimeSpan.FromHours(1)</c>.
    /// </summary>
    public TimeSpan? FailedIndexRecheckInterval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>
    /// Controls whether <see cref="Lockable.DocumentLease{T,TKey}.CommitAsync"/> may succeed for
    /// a lease whose lock has expired, provided no other writer has touched the document since
    /// (the <c>LockKey</c> atomicity check still drives the safety guarantee). Default <c>true</c>.
    /// Set to <c>false</c> to restore the strict-TTL behaviour where every expired commit throws
    /// <see cref="Lockable.LockExpiredException"/>. Individual collections can pin themselves to
    /// either policy by overriding the virtual <c>AllowDelayedCommit</c> property on
    /// <see cref="Lockable.LockableRepositoryCollectionBase{TEntity,TKey}"/>.
    /// </summary>
    public bool AllowDelayedCommit { get; set; } = true;

    /// <summary>
    /// Interval at which the Quilt4Net heartbeat service notifies Quilt4Net that the configured
    /// Atlas firewall openings are still in use. Each tick walks the active <c>MongoDbApiAccess</c>
    /// records and calls the appropriate proxy endpoint (<c>OpenAsync</c> for Open mode,
    /// <c>ReportUsedAsync</c> for Notify mode). Dormant when no access is in either mode, so the
    /// cost is zero when no consumer configures a <c>Quilt4NetApiKey</c>. Set to <c>null</c> to
    /// disable the heartbeat entirely. Default <c>TimeSpan.FromMinutes(5)</c>.
    /// </summary>
    public TimeSpan? Quilt4NetHeartbeatInterval { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How long a dynamic collection keeps its cached state while it is not used. A dynamic collection is one built
    /// with a <see cref="DatabaseContext"/>, such as one per tenant through <see cref="ICollectionProvider"/>. Each
    /// one holds a few kilobytes: the collection instance, the driver's collection, its index and fetch-size state,
    /// and, when the part names the database, the database service. Without a limit, a host that uses a new part per
    /// tenant, customer or day keeps all of it for the life of the process.
    /// <para>
    /// After this time without use, the state is dropped the next time the host uses any collection. The next call
    /// for that part builds it again, checking the collection and assuring its indexes once, as after a restart. A
    /// collection with a recorded index failure is kept, so health checks keep reporting it. A collection built
    /// without a <see cref="DatabaseContext"/> is never dropped.
    /// </para>
    /// Set to <c>null</c> to keep everything for the life of the process. Default <c>TimeSpan.FromHours(1)</c>.
    /// </summary>
    public TimeSpan? DynamicCollectionIdleTime { get; set; } = TimeSpan.FromHours(1);

    /// <summary>
    /// Configuration for monitor. This is by default enabled.
    /// </summary>
    public MonitorOptions Monitor { get; set; } = new();

    /// <summary>
    /// Configure database execution limiter.
    /// </summary>
    public ExecuteLimiterOptions Limiter { get; set; } = new();

    /// <summary>
    /// Optional callback for connection strings that arrive after startup, e.g. from a configuration service.
    /// <c>UseMongoDB</c> invokes it once, whether or not the monitor is enabled, with a ready signal; call the signal
    /// when the connection strings have arrived. The signal runs the startup steps that static connection strings
    /// get in <c>UseMongoDB</c>, in the same order: firewall open, connectivity pre-check, monitor cache load and the
    /// startup index assure, honouring <see cref="UseMongoOptions"/>. They run at most once; a later call returns
    /// the first run's task. The host has already started by then, so an unreachable connection degrades instead
    /// of throwing, even with <see cref="StartupConnectivityMode.FailFast"/>, and the signal's task does not fault.
    /// The monitor starts at once (its API is usable) and loads its cache when the signal runs.
    /// Example usage:
    /// <code>
    /// o.ReadyCallback = (serviceProvider, onReady) =>
    /// {
    ///     var config = serviceProvider.GetService&lt;IMyConfig&gt;();
    ///     config.ConfigurationUpdatedEvent += async (_, _) =>
    ///     {
    ///         if (config.HasConfiguration) await onReady();
    ///     };
    /// };
    /// </code>
    /// </summary>
    public Action<IServiceProvider, Func<Task>> ReadyCallback { get; set; }
}