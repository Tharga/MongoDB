using System;
using System.Collections.Concurrent;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Tharga.MongoDB.Configuration;
using Tharga.MongoDB.Internals;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// #235: the Collections tab draws from the shared <see cref="CollectionInfoCache"/>, and only an open page wrote the
/// monitor's changes into it. The monitor now keeps it in step itself, while it is in use. No database: the factory's
/// events are raised by hand.
/// </summary>
public class MonitorCollectionInfoCacheTests
{
    private const string ConfigurationName = "Default";
    private const string DatabaseName = "CacheDb";
    private const string OtherDatabaseName = "OtherDb";

    private readonly Mock<IMongoDbServiceFactory> _factory = new();
    private readonly CollectionInfoCache _infoCache = new();

    public record CacheEntity : EntityBase;

    private DatabaseMonitor Start()
    {
        _factory.Setup(x => x.SourceName).Returns("TestServer/TestApp");
        var instance = new Mock<IMongoDbInstance>();
        instance.Setup(x => x.RegisteredCollections).Returns(new ConcurrentDictionary<Type, Type>());
        var repositoryConfiguration = new Mock<IRepositoryConfiguration>();
        repositoryConfiguration.Setup(x => x.GetDatabaseConfigurationNames()).Returns([ConfigurationName]);
        var serviceProvider = new ServiceCollection()
            .AddSingleton(Mock.Of<IInitiationLibrary>())
            .AddSingleton(_infoCache)
            .BuildServiceProvider();
        var options = Options.Create(new DatabaseOptions { DefaultConfigurationName = ConfigurationName, Monitor = new MonitorOptions() });

        var monitor = new DatabaseMonitor(
            _factory.Object,
            instance.Object,
            serviceProvider,
            repositoryConfiguration.Object,
            Mock.Of<ICollectionProvider>(),
            new CallLibrary(options),
            new MemoryCollectionCache(),
            Mock.Of<IQueueMonitor>(),
            new ConnectionPoolMonitor(),
            options,
            NullLogger<DatabaseMonitor>.Instance);
        monitor.Start(serviceProvider);
        return monitor;
    }

    private static CollectionInfo Info(string collectionName, string databaseName = DatabaseName) => new()
    {
        ConfigurationName = ConfigurationName,
        DatabaseName = databaseName,
        CollectionName = collectionName,
        Server = "localhost",
        Registration = Registration.NotInCode,
        EntityTypes = [],
        CollectionType = null,
    };

    private static string Key(string collectionName, string databaseName = DatabaseName) => Info(collectionName, databaseName).Key;

    /// <summary>The code uses a collection: the factory reports the access, as it does on every call.</summary>
    private void Access(string collectionName)
    {
        var fingerprint = new CollectionFingerprint { ConfigurationName = ConfigurationName, DatabaseName = DatabaseName, CollectionName = collectionName };
        _factory.Raise(x => x.CollectionAccessEvent += null, new CollectionAccessEventArgs(fingerprint, "localhost", typeof(CacheEntity), null));
    }

    private void Drop(string collectionName)
    {
        var context = new DatabaseContext { ConfigurationName = ConfigurationName, CollectionName = collectionName };
        _factory.Raise(x => x.CollectionDroppedEvent += null, new CollectionDroppedEventArgs(context, ConfigurationName, DatabaseName, collectionName));
    }

    private static RemoteCollectionInfoDto Remote(string collectionName) => new()
    {
        ConfigurationName = ConfigurationName,
        DatabaseName = DatabaseName,
        CollectionName = collectionName,
        SourceName = "Agent/App",
        Server = "localhost",
        Registration = nameof(Registration.Dynamic),
        EntityTypes = [nameof(CacheEntity)],
    };

    [Fact]
    public void Access_CacheInUse_AddsTheCollection()
    {
        //Arrange
        _infoCache.Upsert(Info("Existing"));
        Start();

        //Act
        Access("New");

        //Assert
        _infoCache.TryGet(Key("New"), out _).Should().BeTrue();
    }

    /// <summary>Pin: an empty cache is not in use; a lone entry would be taken for the whole list.</summary>
    [Fact]
    public void Access_CacheEmpty_LeavesItEmpty()
    {
        //Arrange
        Start();

        //Act
        Access("New");

        //Assert
        _infoCache.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void Drop_CacheInUse_RemovesOnlyThatCollection()
    {
        //Arrange
        _infoCache.Upsert(Info("Existing"));
        _infoCache.Upsert(Info("Dropped"));
        _infoCache.Upsert(Info("Dropped", OtherDatabaseName));
        Start();

        //Act
        Drop("Dropped");

        //Assert
        _infoCache.TryGet(Key("Dropped"), out _).Should().BeFalse();
        _infoCache.TryGet(Key("Existing"), out _).Should().BeTrue();
        _infoCache.TryGet(Key("Dropped", OtherDatabaseName), out _).Should().BeTrue();
    }

    [Fact]
    public void RemoteReport_CacheInUse_AddsTheCollection()
    {
        //Arrange
        _infoCache.Upsert(Info("Existing"));
        var monitor = Start();

        //Act
        monitor.IngestCollectionInfo(Remote("Reported"));

        //Assert
        _infoCache.TryGet(Key("Reported"), out var entry).Should().BeTrue();
        entry.Info.Registration.Should().Be(Registration.Dynamic);
    }

    [Fact]
    public void RemoteDrop_CacheInUse_RemovesTheCollection()
    {
        //Arrange
        _infoCache.Upsert(Info("Existing"));
        _infoCache.Upsert(Info("Reported"));
        var monitor = Start();
        monitor.IngestCollectionInfo(Remote("Reported"));

        //Act
        monitor.IngestCollectionDropped("Agent/App", ConfigurationName, DatabaseName, "Reported");

        //Assert
        _infoCache.TryGet(Key("Reported"), out _).Should().BeFalse();
        _infoCache.TryGet(Key("Existing"), out _).Should().BeTrue();
    }
}
