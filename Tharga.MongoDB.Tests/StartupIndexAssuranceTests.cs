using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Tharga.MongoDB.Configuration;
using Tharga.MongoDB.Disk;
using Tharga.MongoDB.Internals;
using Tharga.MongoDB.Tests.Support;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// Coverage for GitHub issue #207: with AssureIndexAtStartup, a registered collection that declares a unique
/// index and does not exist yet is created with its indexes at startup instead of by its first write.
/// </summary>
[Collection("Sequential")]
public class StartupIndexAssuranceTests : IDisposable
{
    private readonly string _databaseName = $"Tharga_MongoDb_Test_{Guid.NewGuid()}";
    private readonly IMongoDbServiceFactory _factory;
    private readonly MongoDbInstance _mongoDbInstance = new();
    private readonly ServiceProvider _serviceProvider;

    public StartupIndexAssuranceTests()
    {
        _factory = TestMongoDbServiceFactory.Build(_databaseName, new InitiationLibrary());

        var services = new ServiceCollection();
        services.AddSingleton(_factory);
        Register<UniqueStartupCollection>(services);
        Register<PlainStartupCollection>(services);
        _serviceProvider = services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _serviceProvider.Dispose();
        _factory.GetMongoDbService(() => null).DropDatabase(_databaseName);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task MissingCollection_WithUniqueIndex_IsCreatedWithTheIndex()
    {
        var created = await StartupIndexAssurance.AssureMissingUniqueIndexesAsync(_serviceProvider, _mongoDbInstance, null);

        created.Should().Be(1);
        (await IndexNamesAsync(UniqueStartupCollection.Name)).Should().Contain(UniqueStartupCollection.UniqueIndexName);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task MissingCollection_WithoutUniqueIndex_IsNotCreated()
    {
        await StartupIndexAssurance.AssureMissingUniqueIndexesAsync(_serviceProvider, _mongoDbInstance, null);

        (await CollectionNamesAsync()).Should().NotContain(PlainStartupCollection.Name);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task ExistingCollection_IsLeftToTheMonitorPass()
    {
        await Database().CreateCollectionAsync(UniqueStartupCollection.Name);

        var created = await StartupIndexAssurance.AssureMissingUniqueIndexesAsync(_serviceProvider, _mongoDbInstance, null);

        created.Should().Be(0);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task WriteDuringStartupPass_LandsAfterTheUniqueIndex()
    {
        var startup = StartupIndexAssurance.AssureMissingUniqueIndexesAsync(_serviceProvider, _mongoDbInstance, null);
        var writes = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            try
            {
                await new UniqueStartupCollection(_factory).AddAsync(new TestEntity { Id = ObjectId.GenerateNewId(), Value = "same-key" });
                return true;
            }
            catch (MongoWriteException e) when (e.WriteError?.Category == ServerErrorCategory.DuplicateKey)
            {
                return false;
            }
        })).ToArray();

        await startup;
        var inserted = (await Task.WhenAll(writes)).Count(x => x);

        inserted.Should().Be(1);
        (await Database().GetCollection<TestEntity>(UniqueStartupCollection.Name).CountDocumentsAsync(FilterDefinition<TestEntity>.Empty)).Should().Be(1);
    }

    private void Register<TCollection>(IServiceCollection services) where TCollection : class
    {
        services.AddTransient<TCollection>();
        _mongoDbInstance.RegisteredCollections.TryAdd(typeof(TCollection), typeof(TCollection));
    }

    private IMongoDatabase Database()
    {
        return new MongoClient("mongodb://localhost:27017").GetDatabase(_databaseName);
    }

    private async Task<string[]> CollectionNamesAsync()
    {
        return (await (await Database().ListCollectionNamesAsync()).ToListAsync()).ToArray();
    }

    private async Task<string[]> IndexNamesAsync(string collectionName)
    {
        var indexes = await (await Database().GetCollection<BsonDocument>(collectionName).Indexes.ListAsync()).ToListAsync();
        return indexes.Select(x => x["name"].AsString).ToArray();
    }

    private class UniqueStartupCollection : DiskRepositoryCollectionBase<TestEntity, ObjectId>
    {
        public const string Name = "UniqueStartup";
        public const string UniqueIndexName = "UniqueValue";

        public UniqueStartupCollection(IMongoDbServiceFactory mongoDbServiceFactory)
            : base(mongoDbServiceFactory, null, null)
        {
        }

        public override string CollectionName => Name;
        public override CreateStrategy CreateCollectionStrategy => CreateStrategy.CreateOnAdd;

        public override IEnumerable<CreateIndexModel<TestEntity>> Indices =>
        [
            new(Builders<TestEntity>.IndexKeys.Ascending(x => x.Value), new CreateIndexOptions { Unique = true, Name = UniqueIndexName })
        ];
    }

    private class PlainStartupCollection : DiskRepositoryCollectionBase<TestEntity, ObjectId>
    {
        public const string Name = "PlainStartup";

        public PlainStartupCollection(IMongoDbServiceFactory mongoDbServiceFactory)
            : base(mongoDbServiceFactory, null, null)
        {
        }

        public override string CollectionName => Name;
        public override CreateStrategy CreateCollectionStrategy => CreateStrategy.CreateOnAdd;

        public override IEnumerable<CreateIndexModel<TestEntity>> Indices =>
        [
            new(Builders<TestEntity>.IndexKeys.Ascending(x => x.Value), new CreateIndexOptions { Name = "PlainValue" })
        ];
    }
}
