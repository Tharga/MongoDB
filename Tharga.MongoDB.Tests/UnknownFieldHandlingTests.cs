using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using Tharga.MongoDB.Disk;
using Tharga.MongoDB.Internals;
using Tharga.MongoDB.Tests.Support;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// GitHub #221: in a rolling deploy the newer version writes a field the older one, still serving, does not know.
/// With <see cref="UnknownFieldHandling.Warn"/> the older instance reads the document, logs the field once, does not
/// write the document back on its own, and keeps the field when it writes the entity. Documents are inserted raw,
/// as the newer version would write them. In the non-parallel collection, since the setting is process-wide.
/// </summary>
[Collection("Sequential")]
public class UnknownFieldHandlingTests : IDisposable
{
    private const string CollectionName = "UnknownFields";

    private readonly string _databaseName = $"Tharga_MongoDb_Test_{Guid.NewGuid()}";
    private readonly IMongoDbServiceFactory _factory;
    private readonly IMongoCollection<BsonDocument> _raw;
    private readonly ListLogger _fieldLogger = new();
    private readonly ListLogger _collectionLogger = new();

    public UnknownFieldHandlingTests()
    {
        _factory = TestMongoDbServiceFactory.Build(_databaseName, new InitiationLibrary());
        _raw = new MongoClient("mongodb://localhost:27017").GetDatabase(_databaseName).GetCollection<BsonDocument>(CollectionName);
        UnknownFields.ResetLogged();
        UnknownFields.Logger = _fieldLogger;
    }

    public void Dispose()
    {
        UnknownFields.Handling = UnknownFieldHandling.Throw;
        UnknownFields.Logger = null;
        UnknownFields.ResetLogged();
        _factory.GetMongoDbService(() => null).DropDatabase(_databaseName);
    }

    private async Task<ObjectId> InsertRawAsync(BsonDocument fields)
    {
        var id = ObjectId.GenerateNewId();
        var document = new BsonDocument("_id", id).AddRange(fields);
        await _raw.InsertOneAsync(document);
        return id;
    }

    private Task<BsonDocument> ReadRawAsync(ObjectId id)
    {
        return _raw.Find(new BsonDocument("_id", id)).SingleAsync();
    }

    private UnknownCollection Create(bool autoClean = false)
    {
        return new UnknownCollection(_factory, _collectionLogger, autoClean);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Default_ReadingADocumentWithAnUnknownField_Throws()
    {
        var id = await InsertRawAsync(new BsonDocument { { "Value", "a" }, { "NewField", "x" } });
        var sut = Create();

        var act = () => sut.GetOneAsync(id);

        (await act.Should().ThrowAsync<Exception>()).Which.ToString().Should().Contain("unhandled fields");
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Warn_GetOneAsync_ReturnsTheDocument()
    {
        UnknownFields.Handling = UnknownFieldHandling.Warn;
        var id = await InsertRawAsync(new BsonDocument { { "Value", "a" }, { "NewField", "x" } });
        var sut = Create();

        var item = await sut.GetOneAsync(id);

        item.Value.Should().Be("a");
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Warn_GetManyAsyncAndStreaming_ReturnTheDocuments()
    {
        UnknownFields.Handling = UnknownFieldHandling.Warn;
        await InsertRawAsync(new BsonDocument { { "Value", "a" }, { "NewField", "x" } });
        await InsertRawAsync(new BsonDocument { { "Value", "b" }, { "NewField", "y" } });
        var sut = Create();

        var many = await sut.GetManyAsync(x => true);
        var streamed = await sut.GetAsync(x => true).ToArrayAsync();

        many.Items.Select(x => x.Value).Should().BeEquivalentTo("a", "b");
        streamed.Select(x => x.Value).Should().BeEquivalentTo("a", "b");
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Warn_ManyReads_LogEachUnknownFieldOnce()
    {
        UnknownFields.Handling = UnknownFieldHandling.Warn;
        var first = await InsertRawAsync(new BsonDocument { { "Value", "a" }, { "NewField", "x" } });
        await InsertRawAsync(new BsonDocument { { "Value", "b" }, { "NewField", "y" } });
        await InsertRawAsync(new BsonDocument { { "Value", "c" }, { "OtherField", 1 } });
        var sut = Create();

        for (var i = 0; i < 3; i++)
        {
            await sut.GetAsync(x => true).ToArrayAsync();
            await sut.GetOneAsync(first);
        }

        _fieldLogger.Warnings.Should().HaveCount(2);
        _fieldLogger.Warnings.Should().ContainSingle(x => x.Contains("NewField") && x.Contains(typeof(TestEntity).FullName!));
        _fieldLogger.Warnings.Should().ContainSingle(x => x.Contains("OtherField") && x.Contains(typeof(TestEntity).FullName!));
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Warn_WithAutoClean_DoesNotWriteTheDocumentBack()
    {
        UnknownFields.Handling = UnknownFieldHandling.Warn;
        var id = await InsertRawAsync(new BsonDocument { { "NewField", "x" } });
        var sut = Create(autoClean: true);

        await sut.GetOneAsync(id);
        await sut.GetManyAsync(x => true);
        await sut.GetAsync(x => true).ToArrayAsync();

        _collectionLogger.Entries.Should().NotContain(x => x.Message.Contains("clean", StringComparison.OrdinalIgnoreCase));
        (await ReadRawAsync(id)).Names.Should().BeEquivalentTo("_id", "NewField");
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Warn_WithoutAutoClean_DoesNotReportNeedsCleaning()
    {
        UnknownFields.Handling = UnknownFieldHandling.Warn;
        var id = await InsertRawAsync(new BsonDocument { { "Value", "a" }, { "NewField", "x" } });
        var sut = Create(autoClean: false);

        await sut.GetOneAsync(id);

        _collectionLogger.Entries.Where(x => x.Level >= LogLevel.Warning).Should().BeEmpty();
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Warn_WritingTheEntityBack_KeepsTheUnknownField()
    {
        UnknownFields.Handling = UnknownFieldHandling.Warn;
        var id = await InsertRawAsync(new BsonDocument { { "Value", "a" }, { "NewField", "x" } });
        var sut = Create();

        var item = await sut.GetOneAsync(id);
        await sut.ReplaceOneAsync(item with { Value = "b" });

        var stored = await ReadRawAsync(id);
        stored["Value"].AsString.Should().Be("b");
        stored["NewField"].AsString.Should().Be("x");
    }

    private sealed class UnknownCollection(IMongoDbServiceFactory factory, ILogger logger, bool autoClean)
        : DiskRepositoryCollectionBase<TestEntity, ObjectId>(factory, logger)
    {
        // ReSharper disable once MemberHidesStaticFromOuterClass -- returns the outer constant on purpose
        public override string CollectionName => UnknownFieldHandlingTests.CollectionName;
        public override bool AutoClean => autoClean;
    }
}
