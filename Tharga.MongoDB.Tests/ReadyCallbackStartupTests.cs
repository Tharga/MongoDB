using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using Tharga.MongoDB.Atlas;
using Tharga.MongoDB.Configuration;
using Tharga.MongoDB.Disk;
using Tharga.MongoDB.Tests.Support;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// GitHub #181: with DatabaseOptions.ReadyCallback (connection strings arrive later), UseMongoDB skipped the firewall
/// open, the connectivity check and the startup index assure, and nothing ran them once the strings arrived. The
/// callback itself was only invoked by the monitor, so with the monitor disabled it was never called. A real host
/// (AddMongoDB + UseMongoDB) on the local MongoDB, reached as 127.0.0.1 so the firewall step is not skipped as
/// localhost, with a stand-in firewall service.
/// </summary>
[Collection("Sequential")]
public class ReadyCallbackStartupTests : IDisposable
{
    private const string CollectionName = "UniqueReady";
    private const string UniqueIndexName = "UniqueValue";

    private readonly string _databaseName = $"Tharga_MongoDb_Test_{Guid.NewGuid()}";
    private readonly CountingFirewall _firewall = new();
    private readonly ListLogger _logger = new();
    private readonly List<MongoStartupFailure> _startupFailures = [];
    private readonly List<IHost> _hosts = [];
    private int _readyCallbackCalls;
    private Func<Task> _onReady;

    public void Dispose()
    {
        foreach (var host in _hosts) host.Dispose();
        new MongoClient("mongodb://localhost:27017").DropDatabase(_databaseName);
    }

    private string ReachableUrl => $"mongodb://127.0.0.1:27017/{_databaseName}";
    private string UnreachableUrl => $"mongodb://127.0.0.1:1/{_databaseName}?serverSelectionTimeoutMS=300&connectTimeoutMS=300";

    private IHost Start(bool late, bool monitorEnabled = false, string url = null)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new ListLoggerProvider(_logger));
        builder.AddMongoDB(o =>
        {
            o.AutoRegisterRepositories = false;
            o.AutoRegisterCollections = false;
            o.RegisterCollections = [new CollectionType<UniqueReadyCollection>()];
            o.AssureIndexAtStartup = true;
            o.Monitor.Enabled = monitorEnabled;
            o.ConnectionStringLoader = (_, _) => Task.FromResult<ConnectionString>(url ?? ReachableUrl);
            o.ConfigurationLoader = _ => Task.FromResult(new MongoDbConfigurationTree
            {
                Configurations = new Dictionary<ConfigurationName, MongoDbConfiguration>
                {
                    { "Default", new MongoDbConfiguration { AccessInfo = new MongoDbApiAccess { PublicKey = "test", PrivateKey = "test", GroupId = "test" } } }
                }
            });
            if (late)
            {
                o.ReadyCallback = (_, onReady) =>
                {
                    Interlocked.Increment(ref _readyCallbackCalls);
                    _onReady = onReady;
                };
            }
        });
        builder.Services.AddSingleton<IMongoDbFirewallStateService>(_firewall);

        var host = builder.Build();
        _hosts.Add(host);
        host.UseMongoDB(o =>
        {
            o.WaitToComplete = true;
            o.Logger = _logger;
            o.StartupConnectivity = StartupConnectivityMode.FailFast;
            o.StartupConnectivityRetryCount = 1;
            o.StartupFailureCallback = (failure, _) =>
            {
                lock (_startupFailures) _startupFailures.Add(failure);
                return Task.CompletedTask;
            };
        });
        return host;
    }

    private async Task<string[]> IndexNamesAsync()
    {
        var database = new MongoClient("mongodb://localhost:27017").GetDatabase(_databaseName);
        var collections = await (await database.ListCollectionNamesAsync()).ToListAsync();
        if (!collections.Contains(CollectionName)) return [];
        var indexes = await (await database.GetCollection<BsonDocument>(CollectionName).Indexes.ListAsync()).ToListAsync();
        return indexes.Select(x => x["name"].AsString).ToArray();
    }

    private static IMongoDbConnectivityState Connectivity(IHost host) => host.Services.GetRequiredService<IMongoDbConnectivityState>();

    [Fact]
    [Trait("Category", "Database")]
    public void Late_MonitorDisabled_InvokesTheReadyCallbackOnce()
    {
        Start(late: true, monitorEnabled: false);

        _readyCallbackCalls.Should().Be(1, "the application hands over the ready signal through this callback, monitor or not");
    }

    [Fact]
    [Trait("Category", "Database")]
    public void Late_MonitorEnabled_InvokesTheReadyCallbackOnce()
    {
        Start(late: true, monitorEnabled: true);

        _readyCallbackCalls.Should().Be(1);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Late_BeforeReady_RunsNoStartupStep()
    {
        var host = Start(late: true);

        _firewall.Calls.Should().Be(0);
        Connectivity(host).Connections.Should().BeEmpty();
        (await IndexNamesAsync()).Should().BeEmpty();
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Late_OnReady_OpensTheFirewallChecksConnectivityAndAssuresIndexes()
    {
        var host = Start(late: true, monitorEnabled: false);

        await _onReady();

        _firewall.Calls.Should().BeGreaterThan(0);
        Connectivity(host).Connections.Should().ContainSingle(x => x.CanConnect);
        (await IndexNamesAsync()).Should().Contain(UniqueIndexName);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Late_MonitorEnabled_OnReady_LoadsTheCacheAndRunsTheSteps()
    {
        var host = Start(late: true, monitorEnabled: true);

        await _onReady();

        _firewall.Calls.Should().BeGreaterThan(0);
        Connectivity(host).Connections.Should().ContainSingle(x => x.CanConnect);
        (await IndexNamesAsync()).Should().Contain(UniqueIndexName);
        _logger.Entries.Should().Contain(x => x.Message.Contains("cache loaded", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Late_SecondOnReady_RunsNothingAgain()
    {
        Start(late: true);
        await _onReady();
        var callsAfterFirst = _firewall.Calls;

        await _onReady();

        _firewall.Calls.Should().Be(callsAfterFirst);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Late_Unreachable_OnReadyCompletesAndReportsTheFailure()
    {
        var host = Start(late: true, url: UnreachableUrl);

        var act = () => _onReady();

        await act.Should().NotThrowAsync("the host has already started, so FailFast cannot stop it");
        _startupFailures.Should().ContainSingle();
        Connectivity(host).IsHealthy.Should().BeFalse();
        _logger.Entries.Should().Contain(x => x.Level == LogLevel.Critical);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Static_UseMongoDB_RunsTheStartupStepsAtOnce()
    {
        var host = Start(late: false);

        _readyCallbackCalls.Should().Be(0);
        _firewall.Calls.Should().BeGreaterThan(0);
        Connectivity(host).Connections.Should().ContainSingle(x => x.CanConnect);
        (await IndexNamesAsync()).Should().Contain(UniqueIndexName);
    }

    [Fact]
    [Trait("Category", "Database")]
    public void Static_Unreachable_FailFastStillThrows()
    {
        var act = () => Start(late: false, url: UnreachableUrl);

        act.Should().Throw<MongoStartupConnectivityException>();
        _startupFailures.Should().ContainSingle();
    }

    internal sealed class UniqueReadyCollection : DiskRepositoryCollectionBase<TestEntity, ObjectId>
    {
        public UniqueReadyCollection(IMongoDbServiceFactory mongoDbServiceFactory)
            : base(mongoDbServiceFactory, null, null)
        {
        }

        // ReSharper disable once MemberHidesStaticFromOuterClass -- returns the outer constant on purpose
        public override string CollectionName => ReadyCallbackStartupTests.CollectionName;
        public override CreateStrategy CreateCollectionStrategy => CreateStrategy.CreateOnAdd;

        public override IEnumerable<CreateIndexModel<TestEntity>> Indices =>
        [
            new(Builders<TestEntity>.IndexKeys.Ascending(x => x.Value), new CreateIndexOptions { Unique = true, Name = UniqueIndexName })
        ];
    }

    private sealed class CountingFirewall : IMongoDbFirewallStateService
    {
        private int _calls;

        public int Calls => _calls;

        public ValueTask<string> AssureFirewallAccessAsync(MongoDbApiAccess accessInfo, bool force = false)
        {
            Interlocked.Increment(ref _calls);
            return ValueTask.FromResult("Opened for the test.");
        }
    }

    private sealed class ListLoggerProvider(ListLogger logger) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => logger;

        public void Dispose()
        {
        }
    }
}
