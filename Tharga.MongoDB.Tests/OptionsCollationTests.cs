using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Moq.AutoMock;
using Tharga.MongoDB.Configuration;
using Tharga.MongoDB.Disk;
using Tharga.MongoDB.Internals;
using Tharga.MongoDB.Tests.Support;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// GitHub #196: Options&lt;TEntity&gt; carries a Collation, so a sorted (and paged) read can follow a language's
/// alphabet, and the count behind TotalCount compares strings the same way as the page.
/// </summary>
[Collection("Sequential")]
public class OptionsCollationTests : IDisposable
{
    // Binary (code point) order puts Ä (U+00C4) before Å (U+00C5) and É after Z.
    private static readonly string[] Names = ["Öberg", "Zander", "Åberg", "Émile", "Adams", "Ärlig", "Eriksson"];
    private static readonly string[] SwedishOrder = ["Adams", "Émile", "Eriksson", "Zander", "Åberg", "Ärlig", "Öberg"];
    private static readonly string[] BinaryOrder = ["Adams", "Eriksson", "Zander", "Ärlig", "Åberg", "Émile", "Öberg"];

    private static readonly Collation Swedish = new("sv");
    private static readonly Collation SwedishIgnoringCase = new("sv", strength: CollationStrength.Secondary);
    private static readonly SortDefinition<TestEntity> ByValue = Builders<TestEntity>.Sort.Ascending(x => x.Value);

    private readonly Mock<IRepositoryConfigurationInternal> _configurationMock;
    private readonly IMongoDbServiceFactory _mongoDbServiceFactory;
    private readonly DatabaseContext _databaseContext;

    public OptionsCollationTests()
    {
        var mocker = new AutoMocker(MockBehavior.Strict);

        _databaseContext = Mock.Of<DatabaseContext>(x => x.DatabasePart == Guid.NewGuid().ToString() && x.ConfigurationName == "Default");
        _configurationMock = new Mock<IRepositoryConfigurationInternal>(MockBehavior.Strict);
        _configurationMock.Setup(x => x.GetDatabaseUrl()).Returns(() => new MongoUrl($"mongodb://localhost:27017/Tharga_MongoDb_Test_{_databaseContext.DatabasePart}"));
        _configurationMock.Setup(x => x.GetConfiguration()).Returns(Mock.Of<MongoDbConfig>());
        _configurationMock.Setup(x => x.GetAssureIndexMode()).Returns(AssureIndexMode.ByName);
        _configurationMock.Setup(x => x.GetConfigurationName()).Returns("Default");
        _configurationMock.Setup(x => x.GetDatabaseContext()).Returns(Mock.Of<DatabaseContext>());

        var configurationLoaderMock = new Mock<IRepositoryConfigurationLoader>(MockBehavior.Strict);
        configurationLoaderMock.Setup(x => x.GetConfiguration(It.IsAny<Func<DatabaseContext>>())).Returns(_configurationMock.Object);
        mocker.Use(configurationLoaderMock);

        var mongoDbClientProvider = new Mock<IMongoDbClientProvider>(MockBehavior.Strict);
        mongoDbClientProvider.Setup(x => x.GetClient(It.IsAny<MongoUrl>())).Returns((MongoUrl mongoUrl) => new MongoClient(MongoClientSettings.FromUrl(mongoUrl)));
        mocker.Use(mongoDbClientProvider);

        mocker.Use((IExecuteLimiter)new ExecuteLimiter(Mock.Of<IOptions<ExecuteLimiterOptions>>(x => x.Value == new ExecuteLimiterOptions()), null));
        mocker.Use<ICollectionPool>(new CollectionPool());
        mocker.Use<IInitiationLibrary>(new InitiationLibrary());

        _mongoDbServiceFactory = mocker.CreateInstance<MongoDbServiceFactory>();
    }

    public void Dispose()
    {
        var databaseName = _configurationMock.Object.GetDatabaseUrl().DatabaseName;
        _mongoDbServiceFactory.GetMongoDbService(() => null).DropDatabase(databaseName);
    }

    private async Task<NamedCollection> CreateAsync(string name, params string[] values)
    {
        var sut = new NamedCollection(_mongoDbServiceFactory, _databaseContext, name);
        await sut.AddManyAsync(values.Select(v => new TestEntity { Id = ObjectId.GenerateNewId(), Value = v }));
        return sut;
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task GetManyAsync_WithoutCollation_SortsByCodePoint()
    {
        var sut = await CreateAsync("NoCollation", Names);

        var result = await sut.GetManyAsync(x => true, new Options<TestEntity> { Sort = ByValue, Limit = 10 });

        result.Items.Select(x => x.Value).Should().Equal(BinaryOrder, "this is the default the collation exists to change");
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task GetManyAsync_WithCollation_SortsInTheLanguagesAlphabet()
    {
        var sut = await CreateAsync("GetMany", Names);

        var result = await sut.GetManyAsync(x => true, new Options<TestEntity> { Sort = ByValue, Collation = Swedish, Limit = 10 });

        result.Items.Select(x => x.Value).Should().Equal(SwedishOrder);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task GetManyAsync_WithCollation_PagesHoldTheRowsThatBelongOnThem()
    {
        var sut = await CreateAsync("Paged", Names);

        var result = await sut.GetManyAsync(x => true, new Options<TestEntity> { Sort = ByValue, Collation = Swedish, Skip = 3, Limit = 2 });

        result.Items.Select(x => x.Value).Should().Equal("Zander", "Åberg");
        result.TotalCount.Should().Be(Names.Length);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task GetAsync_WithCollation_SortsInTheLanguagesAlphabet()
    {
        var sut = await CreateAsync("Get", Names);

        var items = await sut.GetAsync(x => true, new Options<TestEntity> { Sort = ByValue, Collation = Swedish }).ToArrayAsync();

        items.Select(x => x.Value).Should().Equal(SwedishOrder);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task GetProjectionAsync_WithCollation_SortsInTheLanguagesAlphabet()
    {
        var sut = await CreateAsync("GetProjection", Names);

        var items = await sut.GetProjectionAsync<TestProjectionEntity>(x => true, new Options<TestEntity> { Sort = ByValue, Collation = Swedish }).ToArrayAsync();

        items.Select(x => x.Value).Should().Equal(SwedishOrder);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task GetManyProjectionAsync_WithCollation_SortsInTheLanguagesAlphabet()
    {
        var sut = await CreateAsync("GetManyProjection", Names);

        var result = await sut.GetManyProjectionAsync<TestProjectionEntity>(x => true, new Options<TestEntity> { Sort = ByValue, Collation = Swedish, Limit = 10 });

        result.Items.Select(x => x.Value).Should().Equal(SwedishOrder);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task GetManyAsync_CaseInsensitiveCollation_TotalCountAgreesWithTheFilter()
    {
        var sut = await CreateAsync("CountMany", "anna", "Anna", "ANNA", "Bo");

        var result = await sut.GetManyAsync(x => x.Value == "anna", new Options<TestEntity> { Sort = ByValue, Collation = SwedishIgnoringCase, Limit = 2 });

        result.Items.Should().HaveCount(2);
        result.TotalCount.Should().Be(3, "the count compares strings with the same collation as the page");
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task GetManyProjectionAsync_CaseInsensitiveCollation_TotalCountAgreesWithTheFilter()
    {
        var sut = await CreateAsync("CountManyProjection", "anna", "Anna", "ANNA", "Bo");

        var result = await sut.GetManyProjectionAsync<TestProjectionEntity>(x => x.Value == "anna", new Options<TestEntity> { Sort = ByValue, Collation = SwedishIgnoringCase, Limit = 2 });

        result.Items.Should().HaveCount(2);
        result.TotalCount.Should().Be(3, "the count compares strings with the same collation as the page");
    }

    private sealed class NamedCollection : DiskRepositoryCollectionBase<TestEntity, ObjectId>
    {
        private readonly string _collectionName;

        public NamedCollection(IMongoDbServiceFactory factory, DatabaseContext context, string collectionName)
            : base(factory, null, context)
        {
            _collectionName = collectionName;
        }

        public override string CollectionName => _collectionName;
    }
}
