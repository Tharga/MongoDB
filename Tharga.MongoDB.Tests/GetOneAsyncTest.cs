using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using MongoDB.Driver;
using Tharga.MongoDB.Tests.Support;
using Xunit;

namespace Tharga.MongoDB.Tests;

[Collection("Sequential")]
[CollectionDefinition("Sequential", DisableParallelization = true)]
public class GetOneAsyncTest : GenericRepositoryCollectionBaseTestBase
{
    public GetOneAsyncTest()
    {
        Prepare([TestEntityFactory.CreateTestEntity, TestEntityFactory.CreateTestSubEntity, TestEntityFactory.CreateTestEntity]);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Basic()
    {
        //Arrange
        var sut = await GetCollection();

        //Act
        var result = await sut.GetOneAsync(x => true, OneOption<TestEntity>.First);

        //Assert
        result.Should().NotBeNull();
        await VerifyContentAsync(sut);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Default()
    {
        //Arrange
        var sut = await GetCollection();

        //Act
        var result = await sut.GetOneAsync(x => true, OneOption<TestEntity>.First);

        //Assert
        result.Should().NotBeNull();
        await VerifyContentAsync(sut);
    }

    [Fact(Skip = "Not yet supported.")]
    [Trait("Category", "Database")]
    public async Task ByType()
    {
        //Arrange
        // ReSharper disable once UnusedVariable -- kept for the skipped test, whose body is commented out until the feature exists
        var sut = await GetCollection();

        //Act
        //var result = await sut.GetOneAsync<TestEntity>(options: OneOption<TestEntity>.First);

        ////Assert
        //result.Should().NotBeNull();
        //result.GetType().Should().Be(typeof(TestEntity));
        //await VerifyContentAsync(sut);
    }

    [Fact(Skip = "Not yet supported.")]
    [Trait("Category", "Database")]
    public async Task SubType()
    {
        //Arrange
        // ReSharper disable once UnusedVariable -- kept for the skipped test, whose body is commented out until the feature exists
        var sut = await GetCollection();

        //Act
        //var result = await sut.GetOneAsync<TestSubEntity>();

        ////Assert
        //result.Should().NotBeNull();
        //result.GetType().Should().Be(typeof(TestSubEntity));
        //await VerifyContentAsync(sut);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task DiskOrderAsending()
    {
        //Arrange
        var sut = await GetCollection();

        //Act
        var result = await sut.GetOneAsync(null, new OneOption<TestEntity> { Sort = new SortDefinitionBuilder<TestEntity>().Ascending(x => x.Id), Mode = EMode.First });

        //Assert
        result.Should().NotBeNull();
        result.Id.Should().Be(InitialData.First().Id);
        await VerifyContentAsync(sut);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task DiskOrderDescending()
    {
        //Arrange
        var sut = await GetCollection();

        //Act
        var result = await sut.GetOneAsync(null, new OneOption<TestEntity> { Sort = new SortDefinitionBuilder<TestEntity>().Descending(x => x.Id), Mode = EMode.First });

        //Assert
        result.Should().NotBeNull();
        result.Id.Should().Be(InitialData.Last().Id);
        await VerifyContentAsync(sut);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task GetSingleWithMultipeResult()
    {
        //Arrange
        var sut = await GetCollection();

        //Act
        var act = () => sut.GetOneAsync(x => true);

        //Assert
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("Sequence contains more than one element");
        await VerifyContentAsync(sut);
    }
}