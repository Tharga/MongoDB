using System;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Tharga.MongoDB.Internals;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// Coverage for GitHub issue #207 at the library level: the first index assurance of a collection is shared, so
/// concurrent callers wait for it instead of writing before the indexes exist.
/// </summary>
public class IndexAssuranceTests
{
    private const string Server = "test-server";
    private const string Database = "test-db";
    private const string Collection = "test-collection";
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(100);

    private static InitiationLibrary CreateInitiated()
    {
        var library = new InitiationLibrary();
        library.ShouldInitiate(Server, Database, Collection).Should().BeTrue();
        return library;
    }

    [Fact]
    public async Task ConcurrentCaller_WaitsForTheAssuranceInProgress()
    {
        var library = CreateInitiated();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runs = 0;
        Func<Task> assure = async () =>
        {
            Interlocked.Increment(ref runs);
            await gate.Task;
        };

        var first = library.AssureIndexAsync(Server, Database, Collection, assure);
        var second = library.AssureIndexAsync(Server, Database, Collection, assure);
        await Task.Delay(Settle);

        second.IsCompleted.Should().BeFalse("a caller must not go ahead while the indexes are being assured");

        gate.SetResult();
        (await first).Should().BeTrue();
        (await second).Should().BeFalse();
        runs.Should().Be(1);
    }

    [Fact]
    public async Task CompletedAssurance_IsNotRunAgain()
    {
        var library = CreateInitiated();
        var runs = 0;
        Func<Task> assure = () =>
        {
            Interlocked.Increment(ref runs);
            return Task.CompletedTask;
        };

        await library.AssureIndexAsync(Server, Database, Collection, assure);
        var again = library.AssureIndexAsync(Server, Database, Collection, assure);

        again.IsCompleted.Should().BeTrue();
        (await again).Should().BeFalse();
        runs.Should().Be(1);
    }

    [Fact]
    public async Task FailedAssurance_IsRunAgainByTheNextCall_AndWaitersGetTheException()
    {
        var library = CreateInitiated();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Func<Task> failing = async () =>
        {
            await gate.Task;
            throw new InvalidOperationException("assure failed");
        };

        var owner = library.AssureIndexAsync(Server, Database, Collection, failing);
        var waiter = library.AssureIndexAsync(Server, Database, Collection, failing);
        gate.SetResult();

        await ((Func<Task>)(() => owner)).Should().ThrowAsync<InvalidOperationException>();
        await ((Func<Task>)(() => waiter)).Should().ThrowAsync<InvalidOperationException>("a waiter must not write without the index");

        var runs = 0;
        var retried = await library.AssureIndexAsync(Server, Database, Collection, () =>
        {
            Interlocked.Increment(ref runs);
            return Task.CompletedTask;
        });

        retried.Should().BeTrue("a failed assurance is retried by the next call");
        runs.Should().Be(1);
    }

    [Fact]
    public async Task Recheck_RunsAgain_WithoutHoldingOtherCallers()
    {
        var library = CreateInitiated();
        await library.AssureIndexAsync(Server, Database, Collection, () => Task.CompletedTask);
        library.AddFailedInitiateIndex(Server, Database, Collection, IndexFailOperation.Create, "ix", "boom");
        library.RecheckInitiateIndex(Server, Database, Collection).Should().BeTrue();

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recheck = library.AssureIndexAsync(Server, Database, Collection, () => gate.Task);
        var write = library.AssureIndexAsync(Server, Database, Collection, () => Task.CompletedTask);

        write.IsCompleted.Should().BeTrue("a recheck of an already-failed index does not hold writes");
        (await write).Should().BeFalse();
        recheck.IsCompleted.Should().BeFalse();

        gate.SetResult();
        (await recheck).Should().BeTrue();
    }

    [Fact]
    public async Task Forced_RunsWhenAlreadyAssured_WithoutHoldingOtherCallers()
    {
        var library = CreateInitiated();
        await library.AssureIndexAsync(Server, Database, Collection, () => Task.CompletedTask);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var forced = library.AssureIndexAsync(Server, Database, Collection, () => gate.Task, force: true);
        var write = library.AssureIndexAsync(Server, Database, Collection, () => Task.CompletedTask);

        write.IsCompleted.Should().BeTrue("a forced restore does not hold writes");
        forced.IsCompleted.Should().BeFalse();

        gate.SetResult();
        (await forced).Should().BeTrue();
    }

    [Fact]
    public async Task Forced_WaitsForTheFirstAssuranceInProgress()
    {
        var library = CreateInitiated();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = library.AssureIndexAsync(Server, Database, Collection, () => gate.Task);
        var forcedRan = false;

        var forced = library.AssureIndexAsync(Server, Database, Collection, () =>
        {
            forcedRan = true;
            return Task.CompletedTask;
        }, force: true);
        await Task.Delay(Settle);

        forcedRan.Should().BeFalse("two assurances of one collection must not run at the same time");

        gate.SetResult();
        await first;
        (await forced).Should().BeTrue();
        forcedRan.Should().BeTrue();
    }

    [Fact]
    public async Task ResetIndexAssured_MakesTheNextCallersWaitAgain()
    {
        var library = CreateInitiated();
        await library.AssureIndexAsync(Server, Database, Collection, () => Task.CompletedTask);

        library.ResetIndexAssured(Server, Database, Collection);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var owner = library.AssureIndexAsync(Server, Database, Collection, () => gate.Task);
        var waiter = library.AssureIndexAsync(Server, Database, Collection, () => Task.CompletedTask);
        await Task.Delay(Settle);

        waiter.IsCompleted.Should().BeFalse("after a drop, writes wait for the indexes again");

        gate.SetResult();
        (await owner).Should().BeTrue();
        (await waiter).Should().BeFalse();
    }

    [Fact]
    public async Task AssureIndexAsync_Throws_WhenCollectionNotInitiated()
    {
        var library = new InitiationLibrary();

        var act = () => library.AssureIndexAsync(Server, Database, Collection, () => Task.CompletedTask);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }
}
