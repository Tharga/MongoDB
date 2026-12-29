using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using MongoDB.Bson;
using Tharga.MongoDB.Lockable;
using Tharga.MongoDB.Tests.Lockable.Base;
using Tharga.MongoDB.Tests.Support;
using Xunit;

// ReSharper disable AccessToDisposedClosure -- the lambdas run and finish inside the using scope
namespace Tharga.MongoDB.Tests.Lockable;

[Collection("Sequential")]
[CollectionDefinition("Sequential", DisableParallelization = true)]
public class WaitForUpdateTests : LockableTestBase
{
    [Fact]
    [Trait("Category", "Database")]
    public async Task WaitForEntity()
    {
        //Arrange
        var sut = new LockableTestRepositoryCollection(_mongoDbServiceFactory);
        var entity = new LockableTestEntity { Id = ObjectId.GenerateNewId() };
        await sut.AddAsync(entity);

        //Act
        await using var result = await sut.WaitForUpdateAsync(entity.Id);

        //Assert
        result.Entity.Should().NotBeNull();
        result.Entity.Should().Be(entity);
        var item = await sut.GetOneAsync(entity.Id);
        item.Should().NotBeNull();
        item.Lock.Should().NotBeNull();
        item.Lock.ExceptionInfo.Should().BeNull();
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task WaitForLockedEntityThatIsNotReleased()
    {
        //Arrange
        var firstActor = "some actor";
        var sut = new LockableTestRepositoryCollection(_mongoDbServiceFactory);
        var entity = new LockableTestEntity { Id = ObjectId.GenerateNewId() };
        await sut.AddAsync(entity);
        await sut.PickForUpdateAsync(entity.Id, actor: firstActor);

        //Act
        var act = () => sut.WaitForUpdateAsync(entity.Id, waitTimeout: TimeSpan.FromSeconds(1), actor: "test actor");

        //Assert
        await act.Should()
            .ThrowAsync<TimeoutException>()
            .WithMessage("No valid entity has been released for update.");
        var item = await sut.GetOneAsync(entity.Id);
        item.Should().NotBeNull();
        item.Lock.Should().NotBeNull();
        item.Lock.ExceptionInfo.Should().BeNull();
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task WaitForLockedEntityThatIsReleased()
    {
        //Arrange
        var firstActor = "some actor";
        var sut = new LockableTestRepositoryCollection(_mongoDbServiceFactory);
        var entity = new LockableTestEntity { Id = ObjectId.GenerateNewId() };
        await sut.AddAsync(entity);
        await sut.PickForUpdateAsync(entity.Id, actor: firstActor, timeout: TimeSpan.FromSeconds(1));

        //Act
        await using var result = await sut.WaitForUpdateAsync(entity.Id, waitTimeout: TimeSpan.FromSeconds(2));

        //Assert
        result.Entity.Should().NotBeNull();
        var item = await sut.GetOneAsync(entity.Id);
        item.Should().NotBeNull();
        item.Lock.Should().NotBeNull();
        item.Lock.ExceptionInfo.Should().BeNull();
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task WaitForEntityWithException()
    {
        //Arrange
        var firstActor = "some actor";
        var sut = new LockableTestRepositoryCollection(_mongoDbServiceFactory);
        var entity = new LockableTestEntity { Id = ObjectId.GenerateNewId() };
        await sut.AddAsync(entity);
        var scope = await sut.PickForUpdateAsync(entity.Id, actor: firstActor);
        await scope.SetErrorStateAsync(new Exception("Some issue"));

        //Act
        var act = () => sut.WaitForUpdateAsync(entity.Id);

        //Assert
        await act.Should()
            .ThrowAsync<LockErrorException>()
            .WithMessage($"Entity with id '{entity.Id}' has an exception attached.");
        var item = await sut.GetOneAsync(entity.Id);
        item.Should().NotBeNull();
        item.Lock.Should().NotBeNull();
        item.Lock.ExceptionInfo.Should().NotBeNull();
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task WaitForEntityThatDoesNotExist()
    {
        //Arrange
        var sut = new LockableTestRepositoryCollection(_mongoDbServiceFactory);

        //Act
        await using var result = await sut.WaitForUpdateAsync(ObjectId.GenerateNewId());

        //Assert
        result.Should().BeNull();
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task WaitForEntityWithExpiredLock()
    {
        //Arrange
        var firstActor = "some actor";
        var sut = new LockableTestRepositoryCollection(_mongoDbServiceFactory);
        var entity = new LockableTestEntity { Id = ObjectId.GenerateNewId() };
        await sut.AddAsync(entity);
        await sut.PickForUpdateAsync(entity.Id, actor: firstActor, timeout: TimeSpan.Zero);

        //Act
        await using var result = await sut.WaitForUpdateAsync(entity.Id);

        //Assert
        result.Entity.Should().NotBeNull();
        result.Entity.Count.Should().Be(entity.Count);
        var item = await sut.GetOneAsync(entity.Id);
        item.Should().NotBeNull();
        item.Lock.Should().NotBeNull();
        item.Lock.ExceptionInfo.Should().BeNull();
    }

    // GitHub #224: the wait budget fell back to lockTimeout before waitTimeout, so a long lease stretched the wait
    // and a short lease cut it.
    [Fact]
    [Trait("Category", "Database")]
    public async Task LockTimeoutDoesNotStretchTheWait()
    {
        //Arrange
        var sut = new LockableTestRepositoryCollection(_mongoDbServiceFactory);
        var entity = new LockableTestEntity { Id = ObjectId.GenerateNewId() };
        await sut.AddAsync(entity);
        await sut.PickForUpdateAsync(entity.Id, actor: "holder");
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var stopwatch = Stopwatch.StartNew();

        //Act
        var act = () => sut.WaitForUpdateAsync(entity.Id, lockTimeout: TimeSpan.FromMinutes(5), waitTimeout: TimeSpan.FromMilliseconds(500), cancellationToken: guard.Token);

        //Assert
        await act.Should().ThrowAsync<TimeoutException>();
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task ShortLeaseDoesNotCutTheWait()
    {
        //Arrange — the holder's lock expires after 1.5 s; the waiter asks for a 1 s lease inside a 10 s wait.
        var sut = new LockableTestRepositoryCollection(_mongoDbServiceFactory);
        var entity = new LockableTestEntity { Id = ObjectId.GenerateNewId() };
        await sut.AddAsync(entity);
        await sut.PickForUpdateAsync(entity.Id, actor: "holder", timeout: TimeSpan.FromSeconds(1.5));

        //Act
        await using var result = await sut.WaitForUpdateAsync(entity.Id, lockTimeout: TimeSpan.FromSeconds(1), waitTimeout: TimeSpan.FromSeconds(10));

        //Assert
        result.Should().NotBeNull();
        var item = await sut.GetOneAsync(entity.Id);
        (item.Lock.ExpireTime - item.Lock.LockTime).Should().BeCloseTo(TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(50));
    }
}