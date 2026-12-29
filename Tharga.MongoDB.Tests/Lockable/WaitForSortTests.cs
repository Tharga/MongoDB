using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Tharga.MongoDB.Lockable;
using Tharga.MongoDB.Tests.Lockable.Base;
using Tharga.MongoDB.Tests.Support;
using Xunit;

// ReSharper disable AccessToDisposedClosure -- the lambdas run and finish inside the using scope
namespace Tharga.MongoDB.Tests.Lockable;

/// <summary>
/// GitHub #224: a sorted wait blocks until a document in the collection can be locked and takes the first one in sort
/// order. Seeds are ordered so that insertion order alone would not give the expected answer.
/// </summary>
[Collection("Sequential")]
public class WaitForSortTests : LockableTestBase
{
    private static readonly PickOptions<LockableTestEntity> Ascending = new() { Sort = Builders<LockableTestEntity>.Sort.Ascending(x => x.Count) };
    private static readonly PickOptions<LockableTestEntity> Descending = new() { Sort = Builders<LockableTestEntity>.Sort.Descending(x => x.Count) };

    private readonly LockableTestRepositoryCollection _sut;

    public WaitForSortTests()
    {
        _sut = new LockableTestRepositoryCollection(_mongoDbServiceFactory);
    }

    private async Task<LockableTestEntity[]> SeedAsync(params int[] counts)
    {
        var entities = counts.Select(x => new LockableTestEntity { Id = ObjectId.GenerateNewId(), Count = x }).ToArray();
        foreach (var entity in entities) await _sut.AddAsync(entity);
        return entities;
    }

    private async Task<List<EntityScope<LockableTestEntity, ObjectId>>> LockAllAsync(IEnumerable<LockableTestEntity> entities)
    {
        var scopes = new List<EntityScope<LockableTestEntity, ObjectId>>();
        foreach (var entity in entities) scopes.Add(await _sut.PickForUpdateAsync(entity.Id, actor: "holder"));
        return scopes;
    }

    private Task<EntityScope<LockableTestEntity, ObjectId>> WaitAsync(PickSortTests.PickMode mode, PickOptions<LockableTestEntity> pickOptions, TimeSpan? lockTimeout = null, TimeSpan? waitTimeout = null, CancellationToken cancellationToken = default)
    {
        return mode == PickSortTests.PickMode.Update
            ? _sut.WaitForUpdateAsync(pickOptions, lockTimeout, waitTimeout, cancellationToken: cancellationToken)
            : _sut.WaitForDeleteAsync(pickOptions, lockTimeout, waitTimeout, cancellationToken: cancellationToken);
    }

    [Theory]
    [InlineData(PickSortTests.PickMode.Update)]
    [InlineData(PickSortTests.PickMode.Delete)]
    [Trait("Category", "Database")]
    public async Task Ascending_TakesTheLowest(PickSortTests.PickMode mode)
    {
        await SeedAsync(3, 1, 2);

        await using var scope = await WaitAsync(mode, Ascending);

        scope.Entity.Count.Should().Be(1);
    }

    [Theory]
    [InlineData(PickSortTests.PickMode.Update)]
    [InlineData(PickSortTests.PickMode.Delete)]
    [Trait("Category", "Database")]
    public async Task Descending_TakesTheHighest(PickSortTests.PickMode mode)
    {
        await SeedAsync(1, 3, 2);

        await using var scope = await WaitAsync(mode, Descending);

        scope.Entity.Count.Should().Be(3);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task RepeatedWaits_DrainInPriorityOrder()
    {
        await SeedAsync(2, 4, 1, 3);
        var taken = new List<int>();

        for (var i = 0; i < 4; i++)
        {
            await using var scope = await _sut.WaitForDeleteAsync(Ascending, waitTimeout: TimeSpan.FromSeconds(2));
            taken.Add(scope.Entity.Count);
            await scope.CommitAsync();
        }

        taken.Should().Equal(1, 2, 3, 4);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task AllLocked_BlocksUntilOneIsReleased()
    {
        var entities = await SeedAsync(1, 2, 3);
        var holders = await LockAllAsync(entities);

        var wait = _sut.WaitForUpdateAsync(Ascending, waitTimeout: TimeSpan.FromSeconds(5));
        await Task.Delay(300);
        wait.IsCompleted.Should().BeFalse("every document is locked");
        await holders.Single(x => x.Entity.Count == 2).AbandonAsync();

        await using var scope = await wait;
        scope.Entity.Count.Should().Be(2);
        foreach (var holder in holders.Where(x => x.Entity.Count != 2)) await holder.AbandonAsync();
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task EmptyCollection_WaitsForADocumentToArrive()
    {
        var wait = _sut.WaitForUpdateAsync(Ascending, waitTimeout: TimeSpan.FromSeconds(5));
        await Task.Delay(300);
        wait.IsCompleted.Should().BeFalse("an empty queue is waited on, not answered with null");
        await SeedAsync(7);

        await using var scope = await wait;
        scope.Entity.Count.Should().Be(7);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task NothingBecomesAvailable_ThrowsTimeout()
    {
        var holders = await LockAllAsync(await SeedAsync(1));

        var act = () => _sut.WaitForUpdateAsync(Ascending, waitTimeout: TimeSpan.FromMilliseconds(500));

        await act.Should().ThrowAsync<TimeoutException>();
        foreach (var holder in holders) await holder.AbandonAsync();
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task NoSort_IsAnUnorderedWait()
    {
        await SeedAsync(5);

        await using var withEmptyOptions = await _sut.WaitForUpdateAsync(new PickOptions<LockableTestEntity>(), waitTimeout: TimeSpan.FromSeconds(2));
        withEmptyOptions.Entity.Count.Should().Be(5);
        await withEmptyOptions.AbandonAsync();

        await using var withNullOptions = await _sut.WaitForUpdateAsync(null, waitTimeout: TimeSpan.FromSeconds(2));
        withNullOptions.Entity.Count.Should().Be(5);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task ExceptionLockedDocument_IsSkipped()
    {
        var entities = await SeedAsync(2, 1);
        var poisoned = await _sut.PickForUpdateAsync(entities.Single(x => x.Count == 1).Id, actor: "holder");
        await poisoned.SetErrorStateAsync(new Exception("Some issue."));

        await using var scope = await _sut.WaitForUpdateAsync(Ascending, waitTimeout: TimeSpan.FromSeconds(2));

        scope.Entity.Count.Should().Be(2);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task ExpiredLockOnTheFirst_IsReclaimed()
    {
        var entities = await SeedAsync(2, 1);
        await _sut.PickForUpdateAsync(entities.Single(x => x.Count == 1).Id, actor: "holder", timeout: TimeSpan.Zero);

        await using var scope = await _sut.WaitForUpdateAsync(Ascending, waitTimeout: TimeSpan.FromSeconds(2));

        scope.Entity.Count.Should().Be(1);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Cancelled_ThrowsOperationCanceled()
    {
        var holders = await LockAllAsync(await SeedAsync(1));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        var act = () => _sut.WaitForUpdateAsync(Ascending, waitTimeout: TimeSpan.FromSeconds(10), cancellationToken: cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        foreach (var holder in holders) await holder.AbandonAsync();
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task ShortLeaseInsideALongWait_WaitsAndLeasesShort()
    {
        var entities = await SeedAsync(1);
        await _sut.PickForUpdateAsync(entities[0].Id, actor: "holder", timeout: TimeSpan.FromSeconds(1.5));

        await using var scope = await _sut.WaitForUpdateAsync(Ascending, lockTimeout: TimeSpan.FromSeconds(1), waitTimeout: TimeSpan.FromSeconds(10));

        scope.Should().NotBeNull();
        var item = await _sut.GetOneAsync(entities[0].Id);
        (item.Lock.ExpireTime - item.Lock.LockTime).Should().BeCloseTo(TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(50));
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task LongLeaseWithAShortWait_TimesOutOnTheWait()
    {
        var holders = await LockAllAsync(await SeedAsync(1));
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var stopwatch = Stopwatch.StartNew();

        var act = () => _sut.WaitForUpdateAsync(Ascending, lockTimeout: TimeSpan.FromMinutes(5), waitTimeout: TimeSpan.FromMilliseconds(500), cancellationToken: guard.Token);

        await act.Should().ThrowAsync<TimeoutException>();
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
        foreach (var holder in holders) await holder.AbandonAsync();
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Polling_IssuesNoFullCollectionQuery()
    {
        var holders = await LockAllAsync(await SeedAsync(1, 2, 3));
        var reads = 0;
        _mongoDbServiceFactory.CallStartEvent += (_, e) =>
        {
            if (e.FunctionName == nameof(LockableTestRepositoryCollection.GetAsync)) Interlocked.Increment(ref reads);
        };

        var act = () => _sut.WaitForUpdateAsync(Ascending, waitTimeout: TimeSpan.FromSeconds(1));

        await act.Should().ThrowAsync<TimeoutException>();
        reads.Should().Be(0, "a miss on the sorted path must not read the collection to explain itself");
        foreach (var holder in holders) await holder.AbandonAsync();
    }
}
