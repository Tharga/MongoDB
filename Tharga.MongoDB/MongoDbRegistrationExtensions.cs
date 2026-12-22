using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Bson.Serialization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Tharga.MongoDB.Atlas;
using Tharga.MongoDB.Configuration;
using Tharga.MongoDB.Interception;
using Tharga.MongoDB.Internals;
using Tharga.Runtime;

namespace Tharga.MongoDB;

public static class MongoDbRegistrationExtensions
{
    private static Action<ActionEventArgs> _actionEvent;

    private static ICollectionInterceptor[] BuildInterceptorChain(IServiceProvider serviceProvider, DatabaseOptions options)
    {
        return options._collectionInterceptors
            .Select(x => x.Instance ?? (ICollectionInterceptor)serviceProvider.GetRequiredService(x.Type))
            .ToArray();
    }

    public static IServiceCollection AddMongoDB(this IHostApplicationBuilder builder, Action<DatabaseOptions> options = null)
    {
        return AddMongoDB(builder.Services, builder.Configuration, options);
    }

    public static IServiceCollection AddMongoDB(this IServiceCollection services, IConfiguration configuration, Action<DatabaseOptions> options = null)
    {
        var mongoDbInstance = new MongoDbInstance();

        //NOTE: Bind onto the instance instead of copying named properties out of a bound copy. The copy carried
        //a handful of properties and silently dropped every other value the section held, so a CallRecordingLevel
        //or SendTo in appsettings.json never took effect, and the list went stale each time an option was added.
        //DatabaseOptions, MonitorOptions and ExecuteLimiterOptions all carry their defaults as property
        //initialisers, so anything absent from configuration keeps its default, and Bind leaves the
        //delegate-typed properties alone. Precedence is unchanged: configuration first, then the code callback.
        var o = new DatabaseOptions();
        configuration.GetSection("MongoDB").Bind(o);
        options?.Invoke(o);

        // Default per-cluster connection-limit source: the editable config store (Blazor ClusterConfigView
        // writes it, the resolver reads its cache). Skipped when the app supplied its own resolver.
        if (o.Monitor != null)
            o.Monitor.ClusterConnectionLimitResolver ??= (sp, ctx) => sp.GetService<IClusterConfigStore>()?.GetEffectiveLimit(ctx.Cluster);

        services.AddSingleton(Options.Create(o));
        services.AddSingleton(Options.Create(o.Limiter));
        services.AddSingleton(new MonitorRecordingState { Level = o.Monitor?.CallRecordingLevel ?? Configuration.CallRecordingLevel.OnDemand });

        BsonSerializer.TryRegisterSerializer(new FlexibleGuidSerializer(o.GuidStorageFormat));
        UnknownFields.Handling = o.UnknownFieldHandling;

        _actionEvent = o.ActionEvent;
        _actionEvent?.Invoke(new ActionEventArgs(new ActionEventArgs.ActionData { Message = $"Entering {nameof(AddMongoDB)}.", Level = LogLevel.Debug }, new ActionEventArgs.ContextData()));

        RepositoryCollectionBase.ActionEvent += (_, e) => { _actionEvent?.Invoke(e); };

        services.AddAssemblyService();

        services.AddHttpClient();

        services.AddTransient<IExternalIpAddressService, ExternalIpAddressService>();
        services.AddHttpClient(Atlas.AtlasTokenService.HttpClientName);
        services.AddSingleton<Atlas.IAtlasTokenService, Atlas.AtlasTokenService>();
        services.AddTransient<IMongoDbFirewallService, MongoDbFirewallService>();
        services.AddSingleton<ConnectionPoolMonitor>();
        services.AddSingleton<IConnectionPoolMonitor>(sp => sp.GetRequiredService<ConnectionPoolMonitor>());
        services.AddSingleton<IClusterConfigStore, MongoDbClusterConfigStore>();
        // Always register + subscribe the command monitor so capture can be toggled at runtime (locally or from
        // the central monitor). Capture starts in the configured state; when off the handlers no-op (idle cost
        // is just the driver raising the event), and nothing is stored.
        services.AddSingleton(sp =>
        {
            var svc = new CommandMonitorService(sp.GetRequiredService<ILogger<CommandMonitorService>>());
            svc.Enabled = o.Monitor?.EnableCommandMonitoring == true;
            return svc;
        });
        services.AddSingleton<ICommandMonitorService>(sp => sp.GetRequiredService<CommandMonitorService>());
        // Dependency spans are on by default; with no listener on the activity source the emitter does no
        // work at all, so the cost of leaving it registered is a volatile read per command.
        if (o.Monitor?.EnableActivitySource != false)
            services.AddSingleton(new CommandActivityEmitter(o.Monitor?.CaptureCommandText == true));
        services.AddSingleton<IMongoDbClientProvider>(sp =>
            new MongoDbClientProvider(sp.GetRequiredService<CommandMonitorService>(), sp.GetRequiredService<IConnectionPoolMonitor>(), o._clusterConfigurators, sp.GetService<CommandActivityEmitter>()));
        services.AddSingleton<IMongoDbFirewallStateService, MongoDbFirewallStateService>();
        services.AddHttpClient(Atlas.Quilt4NetFirewallProxyClient.HttpClientName);
        services.AddSingleton<Atlas.Quilt4NetFirewallProxyClient>();
        services.AddSingleton<Atlas.Quilt4NetFirewallService>();
        services.AddSingleton<Atlas.Quilt4NetHeartbeatService>();
        services.AddHostedService<Atlas.Quilt4NetHeartbeatService>(sp => sp.GetRequiredService<Atlas.Quilt4NetHeartbeatService>());
        services.AddSingleton<ExecuteLimiter>();
        services.AddSingleton<IExecuteLimiter>(sp => sp.GetRequiredService<ExecuteLimiter>());
        services.AddSingleton<IQueueMonitor>(sp => sp.GetRequiredService<ExecuteLimiter>());
        services.AddSingleton<ICollectionPool, CollectionPool>();
        services.AddSingleton<IInitiationLibrary, InitiationLibrary>();
        services.AddSingleton<CollectionInfoCache>();
        services.AddSingleton<ICollectionProviderCache, CollectionProviderCache>();

        foreach (var interceptorType in o._collectionInterceptors.Where(x => x.Type != null).Select(x => x.Type).Distinct())
        {
            services.TryAddSingleton(interceptorType);
        }

        services.AddSingleton<IMongoDbServiceFactory>(serviceProvider =>
        {
            var mongoDbClientProvider = serviceProvider.GetService<IMongoDbClientProvider>();
            var repositoryConfigurationLoader = serviceProvider.GetService<IRepositoryConfigurationLoader>();
            var mongoDbFirewallStateService = serviceProvider.GetService<IMongoDbFirewallStateService>();
            var executeLimiter = serviceProvider.GetService<IExecuteLimiter>();
            var collectionPool = serviceProvider.GetService<ICollectionPool>();
            var initiationLibrary = serviceProvider.GetService<IInitiationLibrary>();
            var logger = serviceProvider.GetService<ILogger<MongoDbServiceFactory>>();
            var factory = new MongoDbServiceFactory(mongoDbClientProvider, repositoryConfigurationLoader, mongoDbFirewallStateService, executeLimiter, collectionPool, initiationLibrary, logger);
            if (!string.IsNullOrWhiteSpace(o.Monitor?.SourceName))
                factory.SourceName = o.Monitor.SourceName;
            factory.AllowDelayedCommit = o.AllowDelayedCommit;
            factory.CommandMonitor = serviceProvider.GetService<ICommandMonitorService>();
            factory.RecordingState = serviceProvider.GetService<MonitorRecordingState>();
            factory.Interceptors = BuildInterceptorChain(serviceProvider, o);
            return factory;
        });
        services.AddSingleton<RepositoryConfigurationCache>();
        services.AddTransient<IRepositoryConfigurationLoader>(serviceProvider =>
        {
            var mongoUrlBuilderLoader = serviceProvider.GetService<IMongoUrlBuilderLoader>();
            var repositoryConfiguration = serviceProvider.GetService<IRepositoryConfiguration>();
            return new RepositoryConfigurationLoader(mongoUrlBuilderLoader, repositoryConfiguration, o, serviceProvider.GetRequiredService<RepositoryConfigurationCache>());
        });
        services.AddTransient<IMongoUrlBuilderLoader>(serviceProvider => new MongoUrlBuilderLoader(serviceProvider, o));
        services.AddTransient<IRepositoryConfiguration>(serviceProvider => new RepositoryConfiguration(serviceProvider, o));
        services.AddTransient<ICollectionProvider, CollectionProvider>(provider =>
        {
            var collectionPool = provider.GetService<ICollectionPool>();
            var collectionProviderCache = provider.GetService<ICollectionProviderCache>();
            var mongoDbServiceFactory = provider.GetService<IMongoDbServiceFactory>();
            return new CollectionProvider(collectionPool, collectionProviderCache, mongoDbServiceFactory, type =>
            {
                var service = provider.GetService(type);
                return service;
            }, type =>
            {
                mongoDbInstance.RegisteredCollections.TryGetValue(type, out var implementationType);
                return implementationType;
            });
        });

        if (o.AutoRegisterRepositories || o.AutoRegisterCollections)
        {
            _actionEvent?.Invoke(new ActionEventArgs(new ActionEventArgs.ActionData
            {
                Message = $"Looking for assemblies in {string.Join(", ", GetAssemblies(o).Select(x => x.GetName().Name).ToArray())}.",
                Level = LogLevel.Debug
            }, new ActionEventArgs.ContextData()));
        }

        if (o.AutoRegisterRepositories)
        {
            var currentDomainDefinedTypes = AssemblyService.GetTypes<IRepository>(x => !x.IsGenericType && !x.IsInterface, GetAssemblies(o)).ToArray();
            foreach (var repositoryType in currentDomainDefinedTypes)
            {
                var serviceTypes = repositoryType.ImplementedInterfaces
                    .Where(x => x.IsInterface && !x.IsGenericType && x != typeof(IRepository))
                    .Where(x => x.IsOfType<IRepository>())
                    .ToArray();
                if (serviceTypes.Length > 1) throw new InvalidOperationException($"There are {serviceTypes.Length} interfaces for repository type '{repositoryType.Name}' ({string.Join(", ", serviceTypes.Select(x => x.Name))}).");
                var implementationType = repositoryType.AsType();
                var serviceType = serviceTypes.Length == 0 ? implementationType : serviceTypes.Single();

                if (!mongoDbInstance.RegisteredRepositories.TryAdd(serviceType, implementationType))
                {
                    mongoDbInstance.RegisteredRepositories.TryGetValue(serviceType, out var other);
                    if (implementationType.AssemblyQualifiedName != other?.AssemblyQualifiedName)
                    {
                        throw new InvalidOperationException($"There are multiple implementations for interface '{serviceType.Name}' (\n'{implementationType.AssemblyQualifiedName}' and \n'{other?.AssemblyQualifiedName}'). {nameof(DatabaseOptions.AutoRegisterRepositories)} in {nameof(DatabaseOptions)} cannot be used.");
                    }

                    _actionEvent?.Invoke(new ActionEventArgs(new ActionEventArgs.ActionData
                    {
                        Message = "Trying to register the same repository types twice. Perhaps two assemblies in the same application are set to automatically register repositories.",
                        Level = LogLevel.Warning
                    }, new ActionEventArgs.ContextData()));
                }
                else
                {
                    services.AddTransient(serviceType, implementationType);

                    _actionEvent?.Invoke(new ActionEventArgs(new ActionEventArgs.ActionData
                    {
                        Message = $"Auto registered repository {serviceType.Name} ({implementationType.Name}).",
                        Level = LogLevel.Debug
                    }, new ActionEventArgs.ContextData()));
                }
            }
        }

        if (o.RegisterCollections?.Any() ?? false)
        {
            foreach (var registerCollection in o.RegisterCollections)
            {
                RegisterCollection(services, mongoDbInstance, registerCollection.Interface, registerCollection.Implementation, "Manual");
            }
        }

        if (o.AutoRegisterCollections)
        {
            var currentDomainDefinedTypes = AssemblyService.GetTypes<IReadOnlyRepositoryCollection>(x => !x.IsGenericType && !x.IsInterface, GetAssemblies(o)).ToArray();
            foreach (var collectionType in currentDomainDefinedTypes)
            {
                var implementationType = collectionType.AsType();
                var serviceType = ResolveCollectionServiceType(collectionType);
                RegisterCollection(services, mongoDbInstance, serviceType, implementationType, "Auto");
            }
        }

        services.AddTransient<ICollectionTypeService, CollectionTypeService>();
        services.AddSingleton<IMongoDbInstance>(mongoDbInstance);

        // Per-connection reachability surface, independent of the monitor. Populated by the
        // startup connectivity pre-check in UseMongoDB and re-checkable live (e.g. from a
        // readiness/health endpoint). Built on the non-throwing IMongoDbService.GetInfoAsync probe.
        services.AddSingleton<MongoDbConnectivityState>();
        services.AddSingleton<IMongoDbConnectivityState>(sp => sp.GetRequiredService<MongoDbConnectivityState>());

        if (o.Monitor?.Enabled ?? false)
        {
            if (o.Monitor.StorageMode == MonitorStorageMode.Database)
                services.AddSingleton<ICollectionCache, MongoDbCollectionCache>();
            else
                services.AddSingleton<ICollectionCache, MemoryCollectionCache>();
            services.AddSingleton<IDatabaseMonitor, DatabaseMonitor>();
            services.AddSingleton<ICallLibrary, CallLibrary>();
            services.AddSingleton<Internals.ICommunicationLog, Internals.CommunicationLog>();
        }
        else
        {
            services.AddSingleton<IDatabaseMonitor, DatabaseNullMonitor>();
        }

        // Optional periodic sweep that re-attempts any index whose creation has previously failed.
        // Idle in the steady state — each tick early-returns when no collection has failures.
        if (o.FailedIndexRecheckInterval != null)
        {
            services.AddHostedService<FailedIndexRecheckService>();
        }

        return services;
    }

    private static IEnumerable<Assembly> GetAssemblies(DatabaseOptions o)
    {
        TryLoadCacheAssembly(o);
        return (o.AutoRegistrationAssemblies ?? AssemblyService.GetAssemblies()).Union(o._extraAssemblies);
    }

    private static readonly Assembly _frameworkAssembly = typeof(IRepositoryCollection).Assembly;

    /// <summary>
    /// True when <paramref name="type"/> is an interface defined in the Tharga.MongoDB assembly
    /// itself (e.g. <c>IDocumentLeaseTransactionRunner</c>). Such interfaces are framework markers
    /// and must not be considered as candidate service-type bindings during auto-registration.
    /// </summary>
    internal static bool IsThargaMongoDBFrameworkInterface(Type type) => type.Assembly == _frameworkAssembly;

    /// <summary>
    /// Resolves the service-type binding for an auto-discovered collection type. Picks the single
    /// non-framework, non-generic interface the class declares; falls back to the implementation
    /// type itself when none is declared. Throws <see cref="InvalidOperationException"/> if more
    /// than one custom interface is found — auto-registration cannot disambiguate.
    /// </summary>
    internal static Type ResolveCollectionServiceType(TypeInfo collectionType)
    {
        var serviceTypes = collectionType.ImplementedInterfaces
            .Where(x => x.IsInterface && !x.IsGenericType)
            .Where(x => !IsThargaMongoDBFrameworkInterface(x))
            .ToArray();
        if (serviceTypes.Length > 1)
            throw new InvalidOperationException($"There are {serviceTypes.Length} interfaces for collection type '{collectionType.Name}' ({string.Join(", ", serviceTypes.Select(x => x.Name))}).");
        return serviceTypes.Length == 0 ? collectionType.AsType() : serviceTypes.Single();
    }

    [System.Diagnostics.DebuggerNonUserCode]
    private static void TryLoadCacheAssembly(DatabaseOptions o)
    {
        var assemblyPath = Path.Combine(AppContext.BaseDirectory, "Tharga.Cache.MongoDB.dll");
        if (!File.Exists(assemblyPath)) return;

        var cacheAssembly = Assembly.Load(new AssemblyName("Tharga.Cache.MongoDB"));
        o._extraAssemblies.Add(cacheAssembly);
    }

    public static void UseMongoDB(this IHost app, Action<UseMongoOptions> options = null)
    {
        _actionEvent?.Invoke(new ActionEventArgs(new ActionEventArgs.ActionData { Message = $"Entering {nameof(UseMongoDB)}.", Level = LogLevel.Debug }, new ActionEventArgs.ContextData()));

        FlexibleGuidSerializer.Logger = app.Services.GetService<ILoggerFactory>()?.CreateLogger<FlexibleGuidSerializer>();
        UnknownFields.Logger = app.Services.GetService<ILoggerFactory>()?.CreateLogger<PersistableEntityBase>();

        var databaseOptions = app.Services.GetService<IOptions<DatabaseOptions>>();

        var mongoDbInstance = app.Services.GetService<IMongoDbInstance>();
        if (mongoDbInstance == null) throw new InvalidOperationException($"Tharga MongoDB has not been registered. Call {nameof(AddMongoDB)} first.");

        // Merge externally tracked collections into RegisteredCollections
        foreach (var tracked in app.Services.GetServices<TrackedCollectionEntry>())
        {
            mongoDbInstance.RegisteredCollections.TryAdd(tracked.ServiceType, tracked.ImplementationType);
        }

        //NOTE: Set up default configuration
        var repositoryConfiguration = app.Services.GetService<IRepositoryConfiguration>();

        //NOTE: Checks if the Connection Strings will arrive later. If so we cannot start all features of the database, it will be done later.
        var lateConnectionStrins = databaseOptions.Value.ReadyCallback != null;

        var o = new UseMongoOptions
        {
            DatabaseUsage = new DatabaseUsage
            {
                FirewallConfigurationNames = lateConnectionStrins ? [] : repositoryConfiguration.GetDatabaseConfigurationNames().ToArray()
            },
            OpenFirewall = !lateConnectionStrins
        };
        options?.Invoke(o);

        //NOTE: Firewall must be opened BEFORE the monitor starts, because the monitor
        //      reads the _monitor collection which requires database access.
        if (o.OpenFirewall && !lateConnectionStrins)
        {
            var configCount = o.DatabaseUsage.FirewallConfigurationNames.Length;
            o.Logger?.LogInformation("Opening firewall for {count} database configuration(s): [{configs}]",
                configCount, string.Join(", ", o.DatabaseUsage.FirewallConfigurationNames));

            var mongoDbFirewallStateService = app.Services.GetService<IMongoDbFirewallStateService>();
            var mongoDbServiceFactory = app.Services.GetService<IMongoDbServiceFactory>();

            var monitorEnabled = databaseOptions.Value.Monitor?.Enabled ?? false;
            var mustWait = o.WaitToComplete || monitorEnabled;

            var task = Task.Run(async () =>
            {
                var opened = 0;
                var alreadyOpen = 0;
                var skipped = 0;
                var failed = 0;

                try
                {
                    foreach (var configurationName in o.DatabaseUsage.FirewallConfigurationNames)
                    {
                        var configuration = repositoryConfiguration.GetConfiguration(configurationName);
                        if (configuration.AccessInfo.HasFirewallConfiguration())
                        {
                            var mongoDbService = mongoDbServiceFactory.GetMongoDbService(() => new DatabaseContext { ConfigurationName = configurationName });
                            var databaseHostName = mongoDbService.GetDatabaseHostName();
                            if (!databaseHostName.Contains("localhost", StringComparison.InvariantCultureIgnoreCase))
                            {
                                try
                                {
                                    var message = await mongoDbFirewallStateService.AssureFirewallAccessAsync(configuration.AccessInfo);
                                    _actionEvent?.Invoke(new ActionEventArgs(new ActionEventArgs.ActionData { Message = message, Level = LogLevel.Information }, new ActionEventArgs.ContextData()));
                                    o.Logger?.LogInformation("Firewall for {config} ({host}): {message}", configurationName, databaseHostName, message);
                                    if (message.Contains("already", StringComparison.OrdinalIgnoreCase))
                                        alreadyOpen++;
                                    else
                                        opened++;
                                }
                                catch (Exception e)
                                {
                                    failed++;
                                    o.Logger?.LogError(e, "Firewall open FAILED for {config} ({host}).", configurationName, databaseHostName);
                                    _actionEvent?.Invoke(new ActionEventArgs(new ActionEventArgs.ActionData { Message = $"Firewall open FAILED for {configurationName}: {e.Message}", Level = LogLevel.Error, Exception = e }, new ActionEventArgs.ContextData()));
                                }
                            }
                            else
                            {
                                skipped++;
                                o.Logger?.LogInformation("Firewall skipped for {config} ({host}): localhost.", configurationName, databaseHostName);
                            }
                        }
                        else
                        {
                            skipped++;
                            o.Logger?.LogInformation("Firewall skipped for {config}: no firewall configuration.", configurationName);
                        }
                    }
                }
                catch (Exception e)
                {
                    _actionEvent?.Invoke(new ActionEventArgs(new ActionEventArgs.ActionData { Message = e.Message, Level = LogLevel.Critical, Exception = e }, new ActionEventArgs.ContextData()));
                    o.Logger?.LogError(e, "Firewall open process failed.");
                }

                o.Logger?.LogInformation("Firewall summary: {opened} opened, {alreadyOpen} already open, {skipped} skipped, {failed} failed.",
                    opened, alreadyOpen, skipped, failed);
            });

            if (mustWait) Task.WaitAll(task);
        }

        //NOTE: Connectivity pre-check. Verifies each configured connection is reachable (built on
        //      the non-throwing IMongoDbService.GetInfoAsync probe) BEFORE the monitor starts, so
        //      an unreachable database produces an observable, logged, telemetered outcome instead
        //      of an unhandled abort. On failure: log Critical -> await StartupFailureCallback
        //      (flush) -> fail-fast (throw) or degrade (continue). Skipped when connection strings
        //      arrive later (ReadyCallback), mirroring the firewall-open skip above.
        if (!lateConnectionStrins)
        {
            var connectivityState = app.Services.GetService<MongoDbConnectivityState>();
            if (connectivityState != null)
            {
                var results = connectivityState
                    .CheckWithRetryAsync(o.StartupConnectivityRetryCount, o.StartupConnectivityRetryDelay, assureFirewall: true)
                    .GetAwaiter().GetResult();

                var unreachable = results.Where(r => !r.CanConnect).ToArray();
                if (unreachable.Length > 0)
                {
                    var failure = new MongoStartupFailure(unreachable);
                    o.Logger?.LogCritical("MongoDB startup connectivity check failed for {count} configuration(s): {summary}", unreachable.Length, failure.Summary);
                    _actionEvent?.Invoke(new ActionEventArgs(new ActionEventArgs.ActionData { Message = $"MongoDB startup connectivity check failed: {failure.Summary}", Level = LogLevel.Critical }, new ActionEventArgs.ContextData()));

                    if (o.StartupFailureCallback != null)
                    {
                        try
                        {
                            o.StartupFailureCallback(failure, app.Services).GetAwaiter().GetResult();
                        }
                        catch (Exception ex)
                        {
                            o.Logger?.LogError(ex, "StartupFailureCallback threw.");
                        }
                    }

                    if (o.StartupConnectivity == StartupConnectivityMode.FailFast)
                        throw new MongoStartupConnectivityException(failure);

                    o.Logger?.LogWarning("Starting in degraded mode — {count} configuration(s) unreachable. IMongoDbConnectivityState / health checks will report unhealthy until connectivity is restored.", unreachable.Length);
                }
            }
        }

        if (databaseOptions.Value.Monitor?.Enabled ?? false)
        {
            var monitor = app.Services.GetService<IDatabaseMonitor>() as DatabaseMonitor;
            monitor?.Start(app.Services);
        }

        if (o.AssureIndex && databaseOptions.Value.AssureIndexAtStartup && !lateConnectionStrins)
        {
            var task = Task.Run(async () =>
            {
                await StartupIndexAssurance.AssureMissingUniqueIndexesAsync(app.Services, mongoDbInstance, o.Logger);

                try
                {
                    var monitor = app.Services.GetService<IDatabaseMonitor>();
                    await foreach (var collectionInfo in monitor.GetInstancesAsync().Where(x => x.Registration == Registration.Static))
                    {
                        await monitor.RestoreIndexAsync(collectionInfo, false);
                        o.Logger?.LogInformation("Restore index for configuration {Configuration}, database {DatabaseName}, collection {CollectionName}.", collectionInfo.ConfigurationName, collectionInfo.DatabaseName, collectionInfo.CollectionName);
                    }
                }
                catch (Exception e)
                {
                    _actionEvent?.Invoke(new ActionEventArgs(new ActionEventArgs.ActionData { Message = e.Message, Level = LogLevel.Critical, Exception = e }, new ActionEventArgs.ContextData()));
                    o.Logger?.LogError(e, "Index assurance failed.");
                }
            });

            if (o.WaitToComplete) Task.WaitAll(task);
        }
    }

    internal static void RegisterCollection(this IServiceCollection services, IMongoDbInstance mongoDbInstance, Type serviceType, Type implementationType, string regTypeName)
    {
        if (!mongoDbInstance.RegisteredCollections.TryAdd(serviceType, implementationType))
        {
            if (mongoDbInstance.RegisteredCollections.TryGetValue(serviceType, out var other))
            {
                if (other == implementationType)
                {
                    _actionEvent?.Invoke(new ActionEventArgs(new ActionEventArgs.ActionData
                    {
                        Message = $"Collection {serviceType.Name} has already been manually registered.",
                        Level = LogLevel.Trace
                    }, new ActionEventArgs.ContextData()));
                    return;
                }
            }

            throw new InvalidOperationException($"There are multiple implementations for interface '{serviceType.Name}' ('{implementationType.AssemblyQualifiedName}' and '{other?.AssemblyQualifiedName}'). {nameof(DatabaseOptions.AutoRegisterCollections)} in {nameof(DatabaseOptions)} cannot be used.");
        }

        string message = null;
        var constructorInfos = implementationType.GetConstructors();
        if (constructorInfos.Any(x => x.GetParameters().All(y => y.ParameterType != typeof(DatabaseContext))))
        {
            services.AddTransient(serviceType, implementationType);
        }
        else
        {
            message = " Requires ICollectionProvider. Cannot be injected directly to constructor since it is not registered in IOC (IServiceCollection).";
        }

        _actionEvent?.Invoke(new ActionEventArgs(new ActionEventArgs.ActionData
        {
            Message = $"{regTypeName} registered collection {serviceType.Name} ({implementationType.Name}).{message}",
            Level = LogLevel.Debug
        }, new ActionEventArgs.ContextData()));
    }
}