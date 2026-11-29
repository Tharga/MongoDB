using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Tharga.MongoDB.Configuration;
using Tharga.MongoDB.Disk;
using Tharga.MongoDB.Internals;
using Tharga.MongoDB.Tests.Support;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// Coverage for GitHub issue #208. The periodic failed-index sweep called RestoreIndexAsync(force: false), which finds
/// the collection already assured and does nothing, so a failed index was never retried.
/// </summary>
[Collection("Sequential")]
public class FailedIndexRecheckSweepTests : IDisposable
{
    private const string FirstIndexName = "UniqueValue";
    private const string SecondIndexName = "UniqueExtraValue";

    private readonly string _databaseName = $"Tharga_MongoDb_Test_{Guid.NewGuid()}";
    private readonly InitiationLibrary _library = new();
    private readonly IMongoDbServiceFactory _factory;

    public FailedIndexRecheckSweepTests()
    {
        _factory = TestMongoDbServiceFactory.Build(_databaseName, _library);
    }

    public void Dispose()
    {
        _factory.GetMongoDbService(() => null).DropDatabase(_databaseName);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Tick_AfterTheDuplicatesAreRemoved_CreatesTheUniqueIndex()
    {
        var raw = RawCollection();
        await raw.InsertManyAsync([Entity("dup", "a"), Entity("dup", "b")]);
        var sut = new SweepCollection(_factory, uniqueOnExtraValue: false);
        await sut.CountAsync(x => true);
        sut.GetFailedIndices().Should().ContainSingle().Which.Name.Should().Be(FirstIndexName);

        await raw.UpdateOneAsync(x => x.ExtraValue == "b", Builders<TestEntity>.Update.Set(x => x.Value, "unique"));
        await CreateSweep(CreateMonitor(sut)).RunOnceAsync(CancellationToken.None);

        (await IndexNamesAsync()).Should().Contain(FirstIndexName);
        sut.GetFailedIndices().Should().BeEmpty();
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Tick_WithTwoFailedIndexes_CreatesTheOneThatCanBeBuilt()
    {
        var raw = RawCollection();
        await raw.InsertManyAsync([Entity("dup", "dup"), Entity("dup", "dup")]);
        var sut = new SweepCollection(_factory, uniqueOnExtraValue: true);
        await sut.CountAsync(x => true);
        sut.GetFailedIndices().Select(x => x.Name).Should().BeEquivalentTo([FirstIndexName, SecondIndexName]);

        await raw.UpdateOneAsync(Builders<TestEntity>.Filter.Empty, Builders<TestEntity>.Update.Set(x => x.ExtraValue, "unique"));
        await CreateSweep(CreateMonitor(sut)).RunOnceAsync(CancellationToken.None);

        var indexNames = await IndexNamesAsync();
        indexNames.Should().Contain(SecondIndexName, "an index that still fails must not stop the ones after it");
        indexNames.Should().NotContain(FirstIndexName);
        sut.GetFailedIndices().Should().ContainSingle().Which.Name.Should().Be(FirstIndexName);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task ForcedRestore_WithAnIndexThatStillFails_BuildsTheOthersThenThrows()
    {
        var raw = RawCollection();
        await raw.InsertManyAsync([Entity("dup", "dup"), Entity("dup", "dup")]);
        var sut = new SweepCollection(_factory, uniqueOnExtraValue: true);
        await sut.CountAsync(x => true);
        await raw.UpdateOneAsync(Builders<TestEntity>.Filter.Empty, Builders<TestEntity>.Update.Set(x => x.ExtraValue, "unique"));
        var monitor = CreateMonitor(sut);
        var info = monitor.GetCollectionsWithFailedIndices().Single();

        var act = () => monitor.RestoreIndexAsync(info, force: true);

        var thrown = await act.Should().ThrowAsync<MongoCommandException>("the caller still learns that an index failed");
        thrown.Which.Code.Should().Be(11000);
        (await IndexNamesAsync()).Should().Contain(SecondIndexName);
    }

    private static FailedIndexRecheckService CreateSweep(IDatabaseMonitor monitor)
    {
        return new FailedIndexRecheckService(monitor, Options.Create(new DatabaseOptions()), NullLogger<FailedIndexRecheckService>.Instance);
    }

    private DatabaseMonitor CreateMonitor(SweepCollection collection)
    {
        var cached = new CollectionInfo
        {
            ConfigurationName = "Default",
            DatabaseName = collection.DatabaseName,
            CollectionName = collection.CollectionName,
            Server = collection.ServerName,
            Registration = Registration.Static,
            EntityTypes = [nameof(TestEntity)],
            CollectionType = typeof(SweepCollection),
        };

        var instance = new Mock<IMongoDbInstance>();
        instance.Setup(x => x.RegisteredCollections).Returns(new ConcurrentDictionary<Type, Type>());
        var serviceProvider = new ServiceCollection().AddSingleton<IInitiationLibrary>(_library).BuildServiceProvider();
        var cache = new Mock<ICollectionCache>();
        cache.Setup(x => x.LoadAsync()).Returns(Task.CompletedTask);
        cache.Setup(x => x.GetKeys()).Returns([cached.Key]);
        cache.Setup(x => x.GetAll()).Returns([cached]);
        cache.Setup(x => x.AddOrUpdate(It.IsAny<string>(), It.IsAny<Func<string, CollectionInfo>>(), It.IsAny<Func<string, CollectionInfo, CollectionInfo>>()))
            .Returns((string key, Func<string, CollectionInfo> _, Func<string, CollectionInfo, CollectionInfo> update) => update(key, cached));
        cache.Setup(x => x.SaveAsync(It.IsAny<CollectionInfo>())).Returns(Task.CompletedTask);
        var collectionProvider = new Mock<ICollectionProvider>();
        collectionProvider.Setup(x => x.GetCollection(typeof(SweepCollection), It.IsAny<DatabaseContext>())).Returns(collection);
        var options = Options.Create(new DatabaseOptions { Monitor = new MonitorOptions() });

        var monitor = new DatabaseMonitor(
            _factory,
            instance.Object,
            serviceProvider,
            new Mock<IRepositoryConfiguration>().Object,
            collectionProvider.Object,
            new CallLibrary(options),
            cache.Object,
            new Mock<IQueueMonitor>().Object,
            new ConnectionPoolMonitor(),
            options,
            NullLogger<DatabaseMonitor>.Instance);
        monitor.Start(serviceProvider);
        return monitor;
    }

    private IMongoCollection<TestEntity> RawCollection()
    {
        return new MongoClient("mongodb://localhost:27017").GetDatabase(_databaseName).GetCollection<TestEntity>(SweepCollection.Name);
    }

    private async Task<string[]> IndexNamesAsync()
    {
        var indexes = await (await RawCollection().Indexes.ListAsync()).ToListAsync();
        return indexes.Select(x => x["name"].AsString).ToArray();
    }

    private static TestEntity Entity(string value, string extraValue)
    {
        return new TestEntity { Id = ObjectId.GenerateNewId(), Value = value, ExtraValue = extraValue };
    }

    private class SweepCollection : DiskRepositoryCollectionBase<TestEntity, ObjectId>
    {
        public const string Name = "Sweep";
        private readonly bool _uniqueOnExtraValue;

        public SweepCollection(IMongoDbServiceFactory mongoDbServiceFactory, bool uniqueOnExtraValue)
            : base(mongoDbServiceFactory, null, null)
        {
            _uniqueOnExtraValue = uniqueOnExtraValue;
        }

        public override string CollectionName => Name;

        public override IEnumerable<CreateIndexModel<TestEntity>> Indices => _uniqueOnExtraValue
            ?
            [
                new(Builders<TestEntity>.IndexKeys.Ascending(x => x.Value), new CreateIndexOptions { Unique = true, Name = FirstIndexName }),
                new(Builders<TestEntity>.IndexKeys.Ascending(x => x.ExtraValue), new CreateIndexOptions { Unique = true, Name = SecondIndexName })
            ]
            :
            [
                new(Builders<TestEntity>.IndexKeys.Ascending(x => x.Value), new CreateIndexOptions { Unique = true, Name = FirstIndexName })
            ];
    }
}
