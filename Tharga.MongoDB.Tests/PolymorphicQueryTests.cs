using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Tharga.MongoDB.Tests.Support;
using Xunit;

// ReSharper disable RedundantTypeArgumentsOfMethod -- the derived type is the point of each call
namespace Tharga.MongoDB.Tests;

/// <summary>
/// #180: reading one derived type from a collection typed on its base. Each read returns only that branch (the type
/// and its subtypes), typed as the derived type, through the same monitored path as the other reads.
/// </summary>
[Collection("Sequential")]
public class PolymorphicQueryTests : MongoDbTestBase
{
    private readonly PolyAnimalCollection _sut;
    private PolyAnimal _animal;
    private PolyDog _barker;
    private PolyDog _quiet;
    private PolyPuppy _puppy;
    private PolyCat _cat;

    public PolymorphicQueryTests()
    {
        _sut = new PolyAnimalCollection(MongoDbServiceFactory, DatabaseContext);
    }

    private async Task SeedAsync()
    {
        _animal = new PolyAnimal { Name = "Animal" };
        _barker = new PolyDog { Name = "Barker", Barks = true, Rank = 2 };
        _quiet = new PolyDog { Name = "Quiet", Barks = false, Rank = 1 };
        _puppy = new PolyPuppy { Name = "Puppy", Barks = true, Rank = 3, AgeMonths = 4 };
        _cat = new PolyCat { Name = "Cat", Indoor = true };
        foreach (var item in new[] { _animal, _barker, _quiet, _puppy, _cat }) await _sut.AddAsync(item);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task GetAsync_ReturnsTheBranchTyped_SubtypesIncluded()
    {
        await SeedAsync();

        var result = await _sut.GetAsync<PolyDog>().ToArrayAsync();

        result.Select(x => x.Name).Should().BeEquivalentTo(["Barker", "Quiet", "Puppy"]);
        result.Single(x => x.Name == "Puppy").Should().BeOfType<PolyPuppy>().Which.AgeMonths.Should().Be(4);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task GetAsync_FiltersAndSortsOnDerivedMembers()
    {
        await SeedAsync();

        var result = await _sut.GetAsync<PolyDog>(x => x.Barks, new Options<PolyDog> { Sort = Builders<PolyDog>.Sort.Descending(x => x.Rank) }).ToArrayAsync();

        result.Select(x => x.Name).Should().Equal("Puppy", "Barker");
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task GetAsync_WithAFilterDefinition()
    {
        await SeedAsync();

        var result = await _sut.GetAsync(Builders<PolyDog>.Filter.Gt(x => x.Rank, 1)).ToArrayAsync();

        result.Select(x => x.Name).Should().BeEquivalentTo(["Barker", "Puppy"]);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task GetAsync_OfALeafType_ReturnsOnlyIt()
    {
        await SeedAsync();

        (await _sut.GetAsync<PolyPuppy>().ToArrayAsync()).Select(x => x.Name).Should().Equal("Puppy");
        (await _sut.GetAsync<PolyCat>().ToArrayAsync()).Select(x => x.Name).Should().Equal("Cat");
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task GetAsync_WithAProjection_ReadsOnlyThoseFields()
    {
        await SeedAsync();

        var result = await _sut.GetAsync<PolyDog>(options: new Options<PolyDog> { Projection = Builders<PolyDog>.Projection.Include(x => x.Name) }).ToArrayAsync();

        result.Select(x => x.Name).Should().BeEquivalentTo(["Barker", "Quiet", "Puppy"]);
        result.Should().AllSatisfy(x => x.Rank.Should().Be(0));
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task GetManyAsync_PagesTheBranch_AndCountsOnlyIt()
    {
        await SeedAsync();

        var result = await _sut.GetManyAsync<PolyDog>(options: new Options<PolyDog> { Limit = 2, Sort = Builders<PolyDog>.Sort.Ascending(x => x.Rank) });

        result.Items.Select(x => x.Name).Should().Equal("Quiet", "Barker");
        result.TotalCount.Should().Be(3);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task GetManyAsync_WithAFilterDefinition_AndSkip()
    {
        await SeedAsync();

        var result = await _sut.GetManyAsync(Builders<PolyDog>.Filter.Eq(x => x.Barks, true), new Options<PolyDog> { Limit = 1, Skip = 1, Sort = Builders<PolyDog>.Sort.Ascending(x => x.Rank) });

        result.Items.Select(x => x.Name).Should().Equal("Puppy");
        result.TotalCount.Should().Be(2);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task GetOneAsync_ById_ReturnsTheDocument_OnlyWhenItIsOfTheType()
    {
        await SeedAsync();

        (await _sut.GetOneAsync<PolyDog>(_barker.Id)).Should().BeOfType<PolyDog>().Which.Name.Should().Be("Barker");
        (await _sut.GetOneAsync<PolyDog>(_puppy.Id)).Should().BeOfType<PolyPuppy>();
        (await _sut.GetOneAsync<PolyDog>(_cat.Id)).Should().BeNull();
        (await _sut.GetOneAsync<PolyDog>(_animal.Id)).Should().BeNull();
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task GetOneAsync_ByPredicate_AndByFilterWithSort()
    {
        await SeedAsync();

        (await _sut.GetOneAsync<PolyDog>(x => x.Rank == 3)).Should().BeOfType<PolyPuppy>();
        (await _sut.GetOneAsync<PolyCat>()).Name.Should().Be("Cat");
        (await _sut.GetOneAsync(Builders<PolyDog>.Filter.Empty, new OneOption<PolyDog> { Mode = EMode.First, Sort = Builders<PolyDog>.Sort.Descending(x => x.Rank) })).Name.Should().Be("Puppy");
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task GetOneAsync_SingleOfABranchWithMany_Throws()
    {
        await SeedAsync();

        var act = () => _sut.GetOneAsync<PolyDog>(options: OneOption<PolyDog>.Single);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task CountAsync_CountsTheBranch()
    {
        await SeedAsync();

        (await _sut.CountAsync<PolyDog>()).Should().Be(3);
        (await _sut.CountAsync<PolyDog>(x => x.Barks)).Should().Be(2);
        (await _sut.CountAsync(Builders<PolyCat>.Filter.Eq(x => x.Indoor, true))).Should().Be(1);
        (await _sut.CountAsync<PolyAnimal>()).Should().Be(5);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task ASubtypeRegisteredAfterTheFirstRead_IsFound()
    {
        await SeedAsync();
        (await _sut.CountAsync<PolyDog>()).Should().Be(3);

        await _sut.AddAsync(new PolyLateDog { Name = "Late", Rank = 9 });

        var result = await _sut.GetManyAsync<PolyDog>();
        result.Items.Should().ContainSingle(x => x.Name == "Late").Which.Should().BeOfType<PolyLateDog>();
        result.TotalCount.Should().Be(4);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task TheFirstDerivedRead_FindsASubtypeListedInTypes()
    {
        // Written without the driver, so that the subtype is registered only by the collection itself, which happens
        // when it is initiated: after the first read has built its filter, unless the read registers the types first.
        var collection = new PolyFirstReadCollection(MongoDbServiceFactory, DatabaseContext);
        var raw = new MongoClient("mongodb://localhost:27017").GetDatabase(collection.DatabaseName).GetCollection<BsonDocument>("PolyFirstRead");
        await raw.InsertOneAsync(new BsonDocument { { "_id", ObjectId.GenerateNewId() }, { "_t", "PolyFirstReadDog" }, { "Name", "First" }, { "Barks", true }, { "Rank", 1 } });

        var result = await collection.GetManyAsync<PolyDog>();

        result.Items.Should().ContainSingle().Which.Should().BeOfType<PolyFirstReadDog>();
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task DerivedReads_CleanADocumentThatNeedsIt()
    {
        await SeedAsync();
        await _sut.AddAsync(new PolyDirtyDog { Name = "Dirty", Dirty = true });
        var cleaned = 0;
        void OnAction(object sender, ActionEventArgs e)
        {
            if (ReferenceEquals(sender, _sut) && e.Action.Message == "Entity cleaned.") Interlocked.Increment(ref cleaned);
        }

        RepositoryCollectionBase.ActionEvent += OnAction;
        try
        {
            await _sut.GetAsync<PolyDog>().ToArrayAsync();
            await _sut.GetManyAsync<PolyDog>();
            await _sut.GetOneAsync<PolyDog>(x => x.Name == "Dirty");
        }
        finally
        {
            RepositoryCollectionBase.ActionEvent -= OnAction;
        }

        cleaned.Should().Be(3);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task TheMonitorRecordsTheCall_WithTheTypeInItsFilter()
    {
        await SeedAsync();
        var filters = new List<string>();
        var names = new List<string>();
        MongoDbServiceFactory.CallStartEvent += (_, e) => names.Add(e.FunctionName);
        MongoDbServiceFactory.CallEndEvent += (_, e) => filters.Add(e.FilterJsonProvider?.Invoke());

        await _sut.GetManyAsync<PolyDog>(x => x.Barks);
        await _sut.GetAsync<PolyDog>().ToArrayAsync();

        names.Should().Equal("GetManyAsync", "GetAsync");
        filters.Should().AllSatisfy(x => x.Should().Contain("_t").And.Contain("PolyDog").And.Contain("PolyPuppy"));
        filters[0].Should().Contain("Barks");
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task ALockableCollection_ReadsTheBranch()
    {
        var tasks = new PolyTaskCollection(MongoDbServiceFactory);
        await tasks.AddAsync(new PolyTask { Name = "Plain" });
        await tasks.AddAsync(new PolyUrgentTask { Name = "Urgent", Priority = 1 });

        (await tasks.GetManyAsync<PolyUrgentTask>()).Items.Select(x => x.Name).Should().Equal("Urgent");
        (await tasks.GetAsync<PolyUrgentTask>(x => x.Priority == 1).ToArrayAsync()).Should().ContainSingle();
        (await tasks.CountAsync<PolyUrgentTask>()).Should().Be(1);
        (await tasks.GetOneAsync<PolyUrgentTask>(x => x.Name == "Urgent")).Priority.Should().Be(1);
    }
}
