using System;
using System.Linq;
using AwesomeAssertions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using Tharga.MongoDB.Internals;
using Tharga.MongoDB.Tests.Support;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// GitHub #179: fields a <see cref="SubDocumentBase"/> does not know, under each <see cref="UnknownFieldHandling"/>,
/// and how they count in the entity's <see cref="PersistableEntityBase.NeedsCleaning"/>. No server: documents are
/// deserialized in process with the driver's own serializer, so its handling of extra elements, <c>EndInit</c> and the
/// exception it wraps around a sub-document's are the real ones. In the non-parallel collection, since the setting is
/// process-wide.
/// </summary>
[Collection("Sequential")]
public class SubDocumentUnknownFieldTests : IDisposable
{
    private readonly ListLogger _logger = new();

    public SubDocumentUnknownFieldTests()
    {
        UnknownFields.ResetLogged();
        UnknownFields.Logger = _logger;
    }

    public void Dispose()
    {
        UnknownFields.Handling = UnknownFieldHandling.Throw;
        UnknownFields.Logger = null;
        UnknownFields.ResetLogged();
    }

    private static Shipment Read(BsonDocument document)
    {
        return BsonSerializer.Deserialize<Shipment>(document);
    }

    private static BsonDocument Doc(string name, BsonValue value)
    {
        return new BsonDocument { { "_id", ObjectId.GenerateNewId() }, { name, value } };
    }

    [Fact]
    public void Throw_UnknownFieldInASubDocument_FailsNamingTheTypeAndTheField()
    {
        var act = () => Read(Doc("Delivery", new BsonDocument { { "Street", "a" }, { "NewField", "x" } }));

        var exception = act.Should().Throw<Exception>().Which;
        exception.ToString().Should().Contain("unhandled fields").And.Contain($"'{nameof(ShipmentAddress)}'").And.Contain("'NewField'");
    }

    [Theory]
    [InlineData(nameof(Shipment.Lines))]
    [InlineData(nameof(Shipment.LineList))]
    [InlineData(nameof(Shipment.LineSequence))]
    public void Throw_UnknownFieldInAListElement_Fails(string member)
    {
        var act = () => Read(Doc(member, new BsonArray { new BsonDocument("Sku", "a"), new BsonDocument { { "Sku", "b" }, { "NewField", "x" } } }));

        var exception = act.Should().Throw<Exception>().Which;
        exception.ToString().Should().Contain("unhandled fields").And.Contain($"'{nameof(ShipmentLine)}'").And.Contain("'NewField'");
    }

    [Fact]
    public void Warn_UnknownFieldsInSubDocuments_AreReadAndLoggedOncePerTypeAndField()
    {
        UnknownFields.Handling = UnknownFieldHandling.Warn;

        for (var i = 0; i < 3; i++)
        {
            var item = Read(new BsonDocument
            {
                { "Delivery", new BsonDocument { { "Street", "a" }, { "NewField", "x" } } },
                { "Lines", new BsonArray { new BsonDocument { { "Sku", "b" }, { "NewField", "y" } } } }
            });

            item.Delivery.Street.Should().Be("a");
            item.Lines.Single().Sku.Should().Be("b");
        }

        _logger.Warnings.Should().HaveCount(2);
        _logger.Warnings.Should().ContainSingle(x => x.Contains(typeof(ShipmentAddress).FullName!) && x.Contains("NewField"));
        _logger.Warnings.Should().ContainSingle(x => x.Contains(typeof(ShipmentLine).FullName!) && x.Contains("NewField"));
    }

    [Fact]
    public void Warn_UnknownFieldHeldInASubDocument_DoesNotNeedCleaning()
    {
        UnknownFields.Handling = UnknownFieldHandling.Warn;

        var item = Read(Doc("Delivery", new BsonDocument { { "Street", "a" }, { "NewField", "x" } }));

        item.NeedsCleaning().Should().BeFalse("writing it back from an instance that does not know the field would overwrite the newer writer's changes");
    }

    [Theory]
    [InlineData(UnknownFieldHandling.Throw)]
    [InlineData(UnknownFieldHandling.Warn)]
    public void HandledFieldInASubDocument_NeedsCleaning(UnknownFieldHandling handling)
    {
        UnknownFields.Handling = handling;

        var item = Read(Doc("Delivery", new BsonDocument { { "Street", "a" }, { "OldStreet", "x" } }));

        item.Delivery.Street.Should().Be("a");
        item.NeedsCleaning().Should().BeTrue("the sub-document's EndInit took the old field out, so the document is written back without it");
    }

    [Theory]
    [InlineData(nameof(Shipment.Lines))]
    [InlineData(nameof(Shipment.LineList))]
    [InlineData(nameof(Shipment.LineSequence))]
    public void HandledFieldInAListElement_NeedsCleaning(string member)
    {
        var item = Read(Doc(member, new BsonArray { new BsonDocument("Sku", "a"), new BsonDocument { { "Sku", "b" }, { "OldSku", "x" } } }));

        item.NeedsCleaning().Should().BeTrue();
    }

    [Fact]
    public void HandledFieldInASubDocumentOfASubDocument_NeedsCleaning()
    {
        var item = Read(Doc("Delivery", new BsonDocument { { "Street", "a" }, { "Place", new BsonDocument { { "City", "c" }, { "OldCity", "x" } } } }));

        item.Delivery.Place.City.Should().Be("c");
        item.NeedsCleaning().Should().BeTrue();
    }

    [Fact]
    public void Warn_FieldHeldInOneSubDocumentAndHandledInAnother_DoesNotNeedCleaning()
    {
        UnknownFields.Handling = UnknownFieldHandling.Warn;

        var item = Read(new BsonDocument
        {
            { "Delivery", new BsonDocument { { "Street", "a" }, { "OldStreet", "x" } } },
            { "Lines", new BsonArray { new BsonDocument { { "Sku", "b" }, { "NewField", "y" } } } }
        });

        item.NeedsCleaning().Should().BeFalse("a held field anywhere in the document blocks the write-back");
    }

    [Fact]
    public void Warn_FieldHeldInTheRootAndHandledInASubDocument_DoesNotNeedCleaning()
    {
        UnknownFields.Handling = UnknownFieldHandling.Warn;

        var item = Read(new BsonDocument
        {
            { "NewRootField", "z" },
            { "Delivery", new BsonDocument { { "Street", "a" }, { "OldStreet", "x" } } }
        });

        item.NeedsCleaning().Should().BeFalse();
    }

    [Fact]
    public void Warn_FieldHeldInASubDocumentAndHandledInTheRoot_DoesNotNeedCleaning()
    {
        UnknownFields.Handling = UnknownFieldHandling.Warn;

        var item = BsonSerializer.Deserialize<MigratingShipment>(new BsonDocument
        {
            { "OldValue", "z" },
            { "Delivery", new BsonDocument { { "Street", "a" }, { "NewField", "x" } } }
        });

        item.NeedsCleaning().Should().BeFalse();
    }

    [Fact]
    public void NoUnknownFields_WithSubDocumentsAndNulls_DoesNotNeedCleaning()
    {
        UnknownFields.Handling = UnknownFieldHandling.Warn;

        var item = Read(new BsonDocument
        {
            { "Value", "v" },
            { "Delivery", new BsonDocument { { "Street", "a" }, { "Place", BsonNull.Value } } },
            { "Lines", new BsonArray { BsonNull.Value, new BsonDocument("Sku", "b") } },
            { "LineList", BsonNull.Value }
        });

        item.NeedsCleaning().Should().BeFalse();
        _logger.Entries.Should().BeEmpty();
    }

    [Fact]
    public void EntityNotReadFromADocument_DoesNotNeedCleaning()
    {
        var item = new Shipment { Delivery = new ShipmentAddress { Street = "a" }, Lines = [new ShipmentLine { Sku = "b" }] };

        item.NeedsCleaning().Should().BeFalse();
    }

    [Fact]
    public void Warn_SubDocumentThatDoesNotOptIn_StillFailsWithTheDriversError()
    {
        UnknownFields.Handling = UnknownFieldHandling.Warn;

        var act = () => Read(Doc("Note", new BsonDocument { { "Text", "a" }, { "NewField", "x" } }));

        var exception = act.Should().Throw<FormatException>().Which;
        exception.ToString().Should().Contain("NewField").And.NotContain("unhandled fields");
    }

    [Fact]
    public void PositionalRecordSubDocument_IsHandledTheSameWay()
    {
        var document = new BsonDocument("Position", new BsonDocument { { "Lat", 1.0 }, { "Lng", 2.0 }, { "NewField", "x" } });

        var act = () => BsonSerializer.Deserialize<PositionedShipment>(document);
        act.Should().Throw<FormatException>().Which.ToString().Should().Contain($"'{nameof(ShipmentPosition)}'").And.Contain("'NewField'");

        UnknownFields.Handling = UnknownFieldHandling.Warn;
        var item = BsonSerializer.Deserialize<PositionedShipment>(document);

        item.Position.Lat.Should().Be(1);
        item.Position.Lng.Should().Be(2);
        item.Position.ExtraFields.Should().ContainKey("NewField");
        item.NeedsCleaning().Should().BeFalse();
        _logger.Warnings.Should().ContainSingle(x => x.Contains(typeof(ShipmentPosition).FullName!));
    }

    private record MigratingShipment : Shipment
    {
        public override void EndInit()
        {
            CatchAll?.Remove("OldValue");
            base.EndInit();
        }
    }
}
