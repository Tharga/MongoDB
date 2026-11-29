using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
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
/// Coverage for GitHub issue #207. Concurrent first writes to a collection that did not exist yet went ahead
/// before its unique index was created, so duplicates landed and the index then failed for good.
/// </summary>
[Collection("Sequential")]
public class IndexAssuranceRaceTests : IDisposable
{
    private const int ConcurrentWriters = 16;
    private const string SharedKey = "same-key";

    private readonly string _databaseName = $"Tharga_MongoDb_Test_{Guid.NewGuid()}";
    private readonly DatabaseContext _databaseContext;
    private readonly IMongoDbServiceFactory _factory;

    public IndexAssuranceRaceTests()
    {
        _databaseContext = Mock.Of<DatabaseContext>(x => x.ConfigurationName == "Default");
        _factory = TestMongoDbServiceFactory.Build(_databaseName, new InitiationLibrary());
    }

    public void Dispose()
    {
        _factory.GetMongoDbService(() => null).DropDatabase(_databaseName);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task ConcurrentFirstWrites_ToMissingCollection_WaitForTheUniqueIndex()
    {
        var inserted = await RaceInsertsAsync(Enumerable.Repeat(_factory, ConcurrentWriters));

        await AssertSingleDocumentAndIndexAsync(inserted, _factory);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task ConcurrentWrites_AfterDrop_WaitForTheUniqueIndex()
    {
        var seed = new UniqueRaceCollection(_factory, _databaseContext);
        await seed.AddAsync(new TestEntity { Id = ObjectId.GenerateNewId(), Value = "seed" });
        await seed.DropCollectionAsync();

        var inserted = await RaceInsertsAsync(Enumerable.Repeat(_factory, ConcurrentWriters));

        await AssertSingleDocumentAndIndexAsync(inserted, _factory);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task ConcurrentFirstWrites_FromTwoProcesses_WaitForTheUniqueIndex()
    {
        var other = TestMongoDbServiceFactory.Build(_databaseName, new InitiationLibrary());
        var writers = Enumerable.Range(0, ConcurrentWriters).Select(i => i % 2 == 0 ? _factory : other);

        var inserted = await RaceInsertsAsync(writers);

        await AssertSingleDocumentAndIndexAsync(inserted, _factory);
        new UniqueRaceCollection(other, _databaseContext).GetFailedIndices().Should().BeEmpty();
    }

    private async Task<int> RaceInsertsAsync(IEnumerable<IMongoDbServiceFactory> writers)
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = writers
            .Select(factory => new UniqueRaceCollection(factory, _databaseContext))
            .Select(collection => Task.Run(async () =>
            {
                await start.Task;
                try
                {
                    await collection.AddAsync(new TestEntity { Id = ObjectId.GenerateNewId(), Value = SharedKey });
                    return true;
                }
                catch (MongoWriteException e) when (e.WriteError?.Category == ServerErrorCategory.DuplicateKey)
                {
                    return false;
                }
            }))
            .ToArray();

        start.SetResult();
        var results = await Task.WhenAll(attempts);
        return results.Count(x => x);
    }

    private async Task AssertSingleDocumentAndIndexAsync(int inserted, IMongoDbServiceFactory factory)
    {
        var sut = new UniqueRaceCollection(factory, _databaseContext);
        var collection = (await sut.FetchCollectionAsync()).Value;
        var indexNames = (await collection.Indexes.ListAsync()).ToList().Select(x => x["name"].AsString).ToArray();
        var documents = await collection.CountDocumentsAsync(Builders<TestEntity>.Filter.Eq(x => x.Value, SharedKey));

        documents.Should().Be(1, "the unique index must exist before any write lands");
        inserted.Should().Be(1, "every other writer must hit the unique index");
        indexNames.Should().Contain(UniqueRaceCollection.UniqueIndexName);
        sut.GetFailedIndices().Should().BeEmpty();
    }

    private class UniqueRaceCollection : DiskRepositoryCollectionBase<TestEntity, ObjectId>
    {
        public const string UniqueIndexName = "UniqueValue";

        public UniqueRaceCollection(IMongoDbServiceFactory mongoDbServiceFactory, DatabaseContext databaseContext)
            : base(mongoDbServiceFactory, null, databaseContext)
        {
        }

        public override string CollectionName => "UniqueRace";
        public override CreateStrategy CreateCollectionStrategy => CreateStrategy.CreateOnAdd;

        public override IEnumerable<CreateIndexModel<TestEntity>> Indices =>
        [
            new(Builders<TestEntity>.IndexKeys.Ascending(x => x.Value), new CreateIndexOptions { Unique = true, Name = UniqueIndexName })
        ];
    }
}
