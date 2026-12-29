using System.Linq;
using AwesomeAssertions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using Tharga.MongoDB.Internals;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// #180: a read of one derived type becomes a read of the base collection, with a "_t" filter built from the types
/// registered at the time of the call. The driver's own OfType filter is cached at its first call, so a type
/// registered later was never matched.
/// </summary>
public class DerivedTypesTests
{
    public record ShapeBase : EntityBase
    {
        public string Name { get; init; }
    }

    public record ShapeRound : ShapeBase
    {
        public int Size { get; init; }
    }

    public record ShapeCircle : ShapeRound;

    [BsonDiscriminator("shape-oval")]
    public record ShapeOval : ShapeRound;

    public record ShapeSquare : ShapeBase;

    /// <summary>Registered only by the test that checks a late registration.</summary>
    public record ShapeLateRound : ShapeRound;

    private static BsonDocument Render<T>(FilterDefinition<T> filter) =>
        filter.Render(new RenderArgs<T>(BsonSerializer.LookupSerializer<T>(), BsonSerializer.SerializerRegistry));

    private static BsonDocument Render<T>(SortDefinition<T> sort) =>
        sort.Render(new RenderArgs<T>(BsonSerializer.LookupSerializer<T>(), BsonSerializer.SerializerRegistry));

    private static string[] Discriminators(BsonDocument filter) =>
        filter["_t"]["$in"].AsBsonArray.Select(x => x.AsString).ToArray();

    private static void RegisterKnownShapes()
    {
        BsonClassMap.LookupClassMap(typeof(ShapeCircle));
        BsonClassMap.LookupClassMap(typeof(ShapeOval));
        BsonClassMap.LookupClassMap(typeof(ShapeSquare));
    }

    [Fact]
    public void TypeFilter_MatchesTheTypeAndItsRegisteredSubtypes_NotItsSiblingsOrBase()
    {
        RegisterKnownShapes();

        var filter = Render(DerivedTypes.TypeFilter<ShapeBase, ShapeRound>());

        Discriminators(filter).Should().Contain(["ShapeRound", "ShapeCircle", "shape-oval"]);
        Discriminators(filter).Should().NotContain(["ShapeBase", "ShapeSquare"]);
    }

    [Fact]
    public void TypeFilter_OfTheCollectionsOwnType_MatchesEverything()
    {
        RegisterKnownShapes();

        Render(DerivedTypes.TypeFilter<ShapeBase, ShapeBase>()).Should().BeEmpty();
    }

    [Fact]
    public void TypeFilter_IncludesASubtypeRegisteredAfterTheFirstCall()
    {
        RegisterKnownShapes();
        var before = Discriminators(Render(DerivedTypes.TypeFilter<ShapeBase, ShapeRound>()));

        BsonClassMap.LookupClassMap(typeof(ShapeLateRound));
        var after = Discriminators(Render(DerivedTypes.TypeFilter<ShapeBase, ShapeRound>()));

        before.Should().NotContain("ShapeLateRound");
        after.Should().Contain("ShapeLateRound");
    }

    [Fact]
    public void Filter_CombinesTheTypeFilterWithTheDerivedTypesOwnFilter()
    {
        RegisterKnownShapes();

        var filter = Render(DerivedTypes.Filter<ShapeBase, ShapeRound>(Builders<ShapeRound>.Filter.Where(x => x.Size > 3)));

        Discriminators(filter).Should().Contain("ShapeRound");
        filter["Size"].Should().Be(new BsonDocument("$gt", 3));
    }

    [Fact]
    public void Filter_WithoutAFilter_IsTheTypeFilter()
    {
        RegisterKnownShapes();

        var filter = Render(DerivedTypes.Filter<ShapeBase, ShapeRound>(null));

        filter.Names.Should().BeEquivalentTo(["_t"]);
    }

    [Fact]
    public void Sort_OnADerivedMember_RendersForTheBaseCollection()
    {
        var sort = DerivedTypes.Sort<ShapeBase, ShapeRound>(Builders<ShapeRound>.Sort.Descending(x => x.Size).Ascending(x => x.Name));

        Render(sort).ToJson().Should().Be(new BsonDocument { { "Size", -1 }, { "Name", 1 } }.ToJson());
    }

    [Fact]
    public void Sort_None_IsNone()
    {
        DerivedTypes.Sort<ShapeBase, ShapeRound>(null).Should().BeNull();
    }
}
