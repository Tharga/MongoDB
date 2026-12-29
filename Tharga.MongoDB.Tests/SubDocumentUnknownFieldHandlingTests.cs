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
/// GitHub #179: unknown fields inside sub-documents, through a collection. Documents are inserted raw, as a newer
/// version (a field added) or an older one (a field since removed) would have written them. In the non-parallel
/// collection, since the setting is process-wide.
/// </summary>
[Collection("Sequential")]
public class SubDocumentUnknownFieldHandlingTests : IDisposable
{
    private const string CollectionName = "SubDocumentUnknownFields";

    private readonly string _databaseName = $"Tharga_MongoDb_Test_{Guid.NewGuid()}";
    private readonly IMongoDbServiceFactory _factory;
    private readonly IMongoCollection<BsonDocument> _raw;
    private readonly ListLogger _fieldLogger = new();
    private readonly ListLogger _collectionLogger = new();

    public SubDocumentUnknownFieldHandlingTests()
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

    private ShipmentCollection Create(bool autoClean = false)
    {
        return new ShipmentCollection(_factory, _collectionLogger, autoClean);
    }

    private static BsonDocument WithNewFields()
    {
        return new BsonDocument
        {
            { "Value", "a" },
            { "Delivery", new BsonDocument { { "Street", "s" }, { "NewField", "x" } } },
            { "Lines", new BsonArray { new BsonDocument("Sku", "k1"), new BsonDocument { { "Sku", "k2" }, { "NewField", "y" } } } }
        };
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Default_UnknownFieldInASubDocument_ReadFails()
    {
        var id = await InsertRawAsync(WithNewFields());
        var sut = Create();

        var act = () => sut.GetOneAsync(id);

        (await act.Should().ThrowAsync<Exception>()).Which.ToString().Should().Contain("unhandled fields").And.Contain($"'{nameof(ShipmentAddress)}'");
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Warn_UnknownFieldsInSubDocuments_AreReadThroughEachReadPathAndLoggedOnce()
    {
        UnknownFields.Handling = UnknownFieldHandling.Warn;
        var id = await InsertRawAsync(WithNewFields());
        await InsertRawAsync(WithNewFields());
        var sut = Create();

        var one = await sut.GetOneAsync(id);
        var many = await sut.GetManyAsync(x => true);
        var streamed = await sut.GetAsync(x => true).ToArrayAsync();

        one.Delivery.Street.Should().Be("s");
        one.Lines.Select(x => x.Sku).Should().Equal("k1", "k2");
        many.Items.Should().HaveCount(2);
        streamed.Should().HaveCount(2);
        _fieldLogger.Warnings.Should().HaveCount(2);
        _fieldLogger.Warnings.Should().ContainSingle(x => x.Contains(typeof(ShipmentAddress).FullName!) && x.Contains("NewField"));
        _fieldLogger.Warnings.Should().ContainSingle(x => x.Contains(typeof(ShipmentLine).FullName!) && x.Contains("NewField"));
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Warn_WithAutoClean_DoesNotWriteTheDocumentBack()
    {
        UnknownFields.Handling = UnknownFieldHandling.Warn;
        var id = await InsertRawAsync(WithNewFields());
        var before = (await ReadRawAsync(id)).ToJson();
        var sut = Create(autoClean: true);

        await sut.GetOneAsync(id);
        await sut.GetManyAsync(x => true);
        await sut.GetAsync(x => true).ToArrayAsync();

        _collectionLogger.Entries.Should().NotContain(x => x.Message.Contains("clean", StringComparison.OrdinalIgnoreCase));
        (await ReadRawAsync(id)).ToJson().Should().Be(before);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Warn_WritingTheEntityBack_KeepsTheFieldsInsideTheSubDocuments()
    {
        UnknownFields.Handling = UnknownFieldHandling.Warn;
        var id = await InsertRawAsync(WithNewFields());
        var sut = Create();

        var item = await sut.GetOneAsync(id);
        await sut.ReplaceOneAsync(item with { Value = "b" });

        var stored = await ReadRawAsync(id);
        stored["Value"].AsString.Should().Be("b");
        stored["Delivery"]["Street"].AsString.Should().Be("s");
        stored["Delivery"]["NewField"].AsString.Should().Be("x");
        stored["Lines"][1]["Sku"].AsString.Should().Be("k2");
        stored["Lines"][1]["NewField"].AsString.Should().Be("y");
    }

    [Theory]
    [Trait("Category", "Database")]
    [InlineData(UnknownFieldHandling.Throw)]
    [InlineData(UnknownFieldHandling.Warn)]
    public async Task HandledFields_WithAutoClean_AreWrittenBackWithoutThem(UnknownFieldHandling handling)
    {
        UnknownFields.Handling = handling;
        var id = await InsertRawAsync(new BsonDocument
        {
            { "Value", "a" },
            { "Delivery", new BsonDocument { { "Street", "s" }, { "OldStreet", "x" }, { "Place", new BsonDocument { { "City", "c" }, { "OldCity", "y" } } } } },
            { "Lines", new BsonArray { new BsonDocument("Sku", "k1"), new BsonDocument { { "Sku", "k2" }, { "OldSku", "z" } } } }
        });
        var sut = Create(autoClean: true);

        await sut.GetOneAsync(id);

        var stored = await ReadRawAsync(id);
        stored["Delivery"].AsBsonDocument.Names.Should().BeEquivalentTo("Street", "Place");
        stored["Delivery"]["Place"].AsBsonDocument.Names.Should().BeEquivalentTo("City");
        stored["Delivery"]["Place"]["City"].AsString.Should().Be("c");
        stored["Lines"][1].AsBsonDocument.Names.Should().BeEquivalentTo("Sku");
        stored["Lines"][1]["Sku"].AsString.Should().Be("k2");
        _collectionLogger.Entries.Should().Contain(x => x.Message.Contains("has been cleaned"));
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task HandledField_WithoutAutoClean_IsListedAsDirtyAndLeftAlone()
    {
        var dirty = await InsertRawAsync(new BsonDocument { { "Lines", new BsonArray { new BsonDocument { { "Sku", "k" }, { "OldSku", "z" } } } } });
        await InsertRawAsync(new BsonDocument { { "Lines", new BsonArray { new BsonDocument("Sku", "k") } } });
        var before = (await ReadRawAsync(dirty)).ToJson();
        var sut = Create(autoClean: false);

        var items = await sut.GetDirtyAsync().ToArrayAsync();

        items.Select(x => x.Id).Should().Equal(dirty);
        (await ReadRawAsync(dirty)).ToJson().Should().Be(before);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Warn_FieldHeldInOneSubDocumentAndHandledInAnother_IsNotWrittenBack()
    {
        UnknownFields.Handling = UnknownFieldHandling.Warn;
        var id = await InsertRawAsync(new BsonDocument
        {
            { "Delivery", new BsonDocument { { "Street", "s" }, { "OldStreet", "x" } } },
            { "Lines", new BsonArray { new BsonDocument { { "Sku", "k" }, { "NewField", "y" } } } }
        });
        var before = (await ReadRawAsync(id)).ToJson();
        var sut = Create(autoClean: true);

        await sut.GetOneAsync(id);

        (await ReadRawAsync(id)).ToJson().Should().Be(before);
    }

    private sealed class ShipmentCollection(IMongoDbServiceFactory factory, ILogger logger, bool autoClean)
        : DiskRepositoryCollectionBase<Shipment, ObjectId>(factory, logger)
    {
        // ReSharper disable once MemberHidesStaticFromOuterClass -- returns the outer constant on purpose
        public override string CollectionName => SubDocumentUnknownFieldHandlingTests.CollectionName;
        public override bool AutoClean => autoClean;
    }
}
