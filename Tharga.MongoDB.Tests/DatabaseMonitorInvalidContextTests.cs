using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Tharga.MongoDB.Atlas;
using Tharga.MongoDB.Configuration;
using Tharga.MongoDB.Internals;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// Coverage for GitHub issue #212. One persisted context whose database name MongoDB rejects stopped
/// <see cref="DatabaseMonitor.GetInstancesAsync"/>, so no collection after it in the walk could be found.
/// </summary>
[Collection("Sequential")]
public class DatabaseMonitorInvalidContextTests : IAsyncDisposable
{
    private const string ConfigurationName = "Default";
    private const string InvalidPart = "has space";
    private const string ValidPart = "tenant2";
    private const string BaseCollection = "Orders";
    private const string TenantCollection = "Invoices";
    private const string InvalidCollection = "Documents";
    private const string LocalServer = "mongodb://localhost:27017";

    private readonly string _baseDatabase = $"T212_{Guid.NewGuid():N}";
    private readonly WarningLogger _logger = new();

    private string TenantDatabase => $"{_baseDatabase}_{ValidPart}";
    private string InvalidDatabase => $"{_baseDatabase}_{InvalidPart}";

    public async ValueTask DisposeAsync()
    {
        var client = new MongoClient(LocalServer);
        await client.DropDatabaseAsync(_baseDatabase);
        await client.DropDatabaseAsync(TenantDatabase);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task GetInstancesAsync_WithAPersistedContextWhoseDatabaseNameIsInvalid_ReturnsTheCollectionsAfterIt()
    {
        //Arrange
        await SeedAsync();
        var cache = new OrderedCollectionCache([Persisted(InvalidDatabase, InvalidCollection, InvalidPart), Persisted(TenantDatabase, TenantCollection, ValidPart)]);
        var sut = CreateMonitor(cache, CreateRealService);

        //Act
        var result = await sut.GetInstancesAsync(false, null).ToArrayAsync();

        //Assert
        result.Select(x => x.CollectionName).Should().Contain([BaseCollection, TenantCollection]);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task GetInstancesAsync_WithAPersistedContextWhoseDatabaseNameIsInvalid_RemovesItFromCacheAndStorage()
    {
        //Arrange
        await SeedAsync();
        var invalid = Persisted(InvalidDatabase, InvalidCollection, InvalidPart);
        var cache = new OrderedCollectionCache([invalid, Persisted(TenantDatabase, TenantCollection, ValidPart)]);
        var sut = CreateMonitor(cache, CreateRealService);

        //Act
        await sut.GetInstancesAsync(false, null).ToArrayAsync();

        //Assert
        cache.TryGet(invalid.Key, out _).Should().BeFalse();
        cache.Deleted.Should().ContainSingle().Which.Should().Be((InvalidDatabase, InvalidCollection));
        _logger.Warnings.Should().ContainSingle().Which.Should().Contain(ConfigurationName).And.Contain(InvalidPart);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task GetInstancesAsync_WhenTheServerRejectsTheDatabaseName_RemovesTheContextAndContinues()
    {
        //Arrange
        await SeedAsync();
        var rejected = Persisted($"{_baseDatabase}_rejected", InvalidCollection, "rejected");
        var cache = new OrderedCollectionCache([rejected, Persisted(TenantDatabase, TenantCollection, ValidPart)]);
        var sut = CreateMonitor(cache, context => context.DatabasePart == "rejected" ? ServiceThrowing(InvalidNamespace(), rejected.DatabaseName) : CreateRealService(context));

        //Act
        var result = await sut.GetInstancesAsync(false, null).ToArrayAsync();

        //Assert
        result.Select(x => x.CollectionName).Should().Contain([BaseCollection, TenantCollection]);
        cache.Deleted.Should().ContainSingle().Which.Should().Be((rejected.DatabaseName, InvalidCollection));
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task GetInstancesAsync_WhenAContextFailsForAnotherReason_ThrowsAndKeepsTheEntry()
    {
        //Arrange
        await SeedAsync();
        var unreachable = Persisted($"{_baseDatabase}_down", InvalidCollection, "down");
        var cache = new OrderedCollectionCache([unreachable]);
        var sut = CreateMonitor(cache, context => context.DatabasePart == "down" ? ServiceThrowing(new TimeoutException("Server selection timed out."), unreachable.DatabaseName) : CreateRealService(context));

        //Act
        var act = async () => await sut.GetInstancesAsync(false, null).ToArrayAsync();

        //Assert
        await act.Should().ThrowAsync<TimeoutException>("a connectivity failure is not a fault of the entry, so it must not be deleted");
        cache.Deleted.Should().BeEmpty();
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Server_RejectingADatabaseName_AnswersWithTheCodeTheWalkRecognises()
    {
        //Arrange
        var service = CreateRealService(new DatabaseContext { ConfigurationName = ConfigurationName, DatabasePart = InvalidPart });

        //Act
        var act = () => service.ReadAllCleanInfoAsync(null);

        //Assert
        var thrown = await act.Should().ThrowAsync<MongoCommandException>();
        DatabaseNameRules.IsInvalidNamespace(thrown.Which).Should().BeTrue($"the server answered code {thrown.Which.Code} ({thrown.Which.CodeName})");
    }

    [Theory]
    [InlineData(Registration.Dynamic, null, "Document_tenant", true)]
    [InlineData(Registration.Dynamic, Registration.NotInCode, "Document_tenant", true)]
    [InlineData(Registration.Dynamic, Registration.Dynamic, "Document_tenant", false)]
    [InlineData(Registration.Static, null, "Document_tenant", false)]
    [InlineData(Registration.Dynamic, null, "Document_has space", false)]
    public void ShouldPersistOnAccess_PersistsNewDynamicCollectionsWithAValidDatabaseName(Registration registration, Registration? previous, string databaseName, bool expected)
    {
        //Arrange
        var item = Persisted(databaseName, InvalidCollection, "part") with { Registration = registration };

        //Act
        var result = DatabaseMonitor.ShouldPersistOnAccess(item, previous);

        //Assert
        result.Should().Be(expected);
    }

    private async Task SeedAsync()
    {
        var client = new MongoClient(LocalServer);
        await client.GetDatabase(_baseDatabase).GetCollection<BsonDocument>(BaseCollection).InsertOneAsync(new BsonDocument("Value", 1));
        await client.GetDatabase(TenantDatabase).GetCollection<BsonDocument>(TenantCollection).InsertOneAsync(new BsonDocument("Value", 1));
    }

    private static CollectionInfo Persisted(string databaseName, string collectionName, string databasePart)
    {
        return new CollectionInfo
        {
            ConfigurationName = ConfigurationName,
            DatabaseName = databaseName,
            CollectionName = collectionName,
            DatabasePart = databasePart,
            Server = "localhost",
            Registration = Registration.Dynamic,
            EntityTypes = ["Entity"],
            CollectionType = null,
        };
    }

    private IMongoDbService CreateRealService(DatabaseContext context)
    {
        var databaseName = string.IsNullOrEmpty(context?.DatabasePart) ? _baseDatabase : $"{_baseDatabase}_{context.DatabasePart}";
        var configuration = new Mock<IRepositoryConfigurationInternal>();
        configuration.Setup(x => x.GetDatabaseUrl()).Returns(new MongoUrl($"{LocalServer}/{databaseName}"));
        configuration.Setup(x => x.GetDatabaseContext()).Returns(context ?? new DatabaseContext());
        configuration.Setup(x => x.GetConfigurationName()).Returns(ConfigurationName);
        configuration.Setup(x => x.GetConfiguration()).Returns(new MongoDbConfig { AccessInfo = new MongoDbApiAccess() });
        var clientProvider = new Mock<IMongoDbClientProvider>();
        clientProvider.Setup(x => x.GetClient(It.IsAny<MongoUrl>())).Returns((MongoUrl url) => new MongoClient(MongoClientSettings.FromUrl(url)));
        var firewall = new Mock<IMongoDbFirewallStateService>();
        firewall.Setup(x => x.AssureFirewallAccessAsync(It.IsAny<MongoDbApiAccess>(), It.IsAny<bool>())).Returns(ValueTask.FromResult("Firewall checked."));
        return new MongoDbService(configuration.Object, firewall.Object, clientProvider.Object, Mock.Of<IExecuteLimiter>(), Mock.Of<ICollectionPool>(), Mock.Of<IInitiationLibrary>(), NullLogger.Instance);
    }

    private static IMongoDbService ServiceThrowing(Exception exception, string databaseName)
    {
        var service = new Mock<IMongoDbService>();
        service.Setup(x => x.GetDatabaseName()).Returns(databaseName);
        service.Setup(x => x.ReadAllCleanInfoAsync(It.IsAny<string>())).ThrowsAsync(exception);
        return service.Object;
    }

    private static MongoCommandException InvalidNamespace()
    {
        var connectionId = new global::MongoDB.Driver.Core.Connections.ConnectionId(new global::MongoDB.Driver.Core.Servers.ServerId(new global::MongoDB.Driver.Core.Clusters.ClusterId(), new System.Net.DnsEndPoint("localhost", 27017)));
        var result = new BsonDocument { { "ok", 0 }, { "errmsg", "Invalid database name" }, { "code", 73 }, { "codeName", "InvalidNamespace" } };
        return new MongoCommandException(connectionId, "Command listCollections failed: Invalid database name.", new BsonDocument("listCollections", 1), result);
    }

    private DatabaseMonitor CreateMonitor(ICollectionCache cache, Func<DatabaseContext, IMongoDbService> serviceFor)
    {
        var factory = new Mock<IMongoDbServiceFactory>();
        factory.Setup(x => x.SourceName).Returns("TestServer/TestApp");
        factory.Setup(x => x.GetMongoDbService(It.IsAny<Func<DatabaseContext>>())).Returns((Func<DatabaseContext> context) => serviceFor(context()));
        var instance = new Mock<IMongoDbInstance>();
        instance.Setup(x => x.RegisteredCollections).Returns(new ConcurrentDictionary<Type, Type>());
        var repositoryConfiguration = new Mock<IRepositoryConfiguration>();
        repositoryConfiguration.Setup(x => x.GetDatabaseConfigurationNames()).Returns([ConfigurationName]);
        var serviceProvider = new ServiceCollection().AddSingleton(Mock.Of<IInitiationLibrary>()).BuildServiceProvider();
        var options = Options.Create(new DatabaseOptions { DefaultConfigurationName = ConfigurationName, Monitor = new MonitorOptions() });

        var monitor = new DatabaseMonitor(
            factory.Object,
            instance.Object,
            serviceProvider,
            repositoryConfiguration.Object,
            new Mock<ICollectionProvider>().Object,
            new CallLibrary(options),
            cache,
            new Mock<IQueueMonitor>().Object,
            new ConnectionPoolMonitor(),
            options,
            _logger);
        monitor.Start(serviceProvider);
        return monitor;
    }

    private sealed class OrderedCollectionCache : ICollectionCache
    {
        private readonly List<CollectionInfo> _entries;

        public OrderedCollectionCache(IEnumerable<CollectionInfo> entries)
        {
            _entries = entries.ToList();
        }

        public List<(string DatabaseName, string CollectionName)> Deleted { get; } = [];

        public bool TryGet(string key, out CollectionInfo value)
        {
            value = _entries.FirstOrDefault(x => x.Key == key);
            return value != null;
        }

        public CollectionInfo AddOrUpdate(string key, Func<string, CollectionInfo> addFactory, Func<string, CollectionInfo, CollectionInfo> updateFactory)
        {
            var value = TryGet(key, out var existing) ? updateFactory(key, existing) : addFactory(key);
            Set(key, value);
            return value;
        }

        public bool TryRemove(string key, out CollectionInfo value)
        {
            if (!TryGet(key, out value)) return false;
            _entries.Remove(value);
            return true;
        }

        public void Set(string key, CollectionInfo value)
        {
            var index = _entries.FindIndex(x => x.Key == key);
            if (index < 0) _entries.Add(value);
            else _entries[index] = value;
        }

        public IEnumerable<CollectionInfo> GetAll() => _entries.ToArray();
        public IEnumerable<string> GetKeys() => _entries.Select(x => x.Key).ToArray();
        public void Clear() => _entries.Clear();
        public Task LoadAsync() => Task.CompletedTask;
        public Task SaveAsync(CollectionInfo info) => Task.CompletedTask;
        public Task ResetAsync() => Task.CompletedTask;

        public Task DeleteAsync(string databaseName, string collectionName)
        {
            Deleted.Add((databaseName, collectionName));
            return Task.CompletedTask;
        }
    }

    private sealed class WarningLogger : ILogger<DatabaseMonitor>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Warnings.Add(formatter(state, exception));
        }
    }
}
