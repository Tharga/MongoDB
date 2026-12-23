using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Tharga.MongoDB.Internals;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// GitHub #224: the lock wait blocked a thread-pool thread for the whole wait (WaitHandle.WaitAny inside an async
/// method). WaitOneAsync waits on the same release signal without holding a thread. No server.
/// </summary>
public class WaitHandleExtensionsTests
{
    [Fact]
    public async Task Waiting_DoesNotBlockTheCaller()
    {
        using var handle = new AutoResetEvent(false);
        var stopwatch = Stopwatch.StartNew();

        var wait = handle.WaitOneAsync(TimeSpan.FromSeconds(2), CancellationToken.None);

        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromMilliseconds(500), "the call must return a pending task, not wait itself");
        wait.IsCompleted.Should().BeFalse();
        handle.Set();
        (await wait.WaitAsync(TimeSpan.FromSeconds(2))).Should().BeTrue();
    }

    [Fact]
    public async Task Signalled_ReturnsTrue()
    {
        using var handle = new AutoResetEvent(false);
        var wait = handle.WaitOneAsync(TimeSpan.FromSeconds(5), CancellationToken.None);

        handle.Set();

        (await wait.WaitAsync(TimeSpan.FromSeconds(2))).Should().BeTrue();
    }

    [Fact]
    public async Task NotSignalled_ReturnsFalseAfterTheTimeout()
    {
        using var handle = new AutoResetEvent(false);

        var signalled = await handle.WaitOneAsync(TimeSpan.FromMilliseconds(100), CancellationToken.None);

        signalled.Should().BeFalse();
    }

    [Fact]
    public async Task Cancelled_ReturnsFalseBeforeTheTimeout()
    {
        using var handle = new AutoResetEvent(false);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var stopwatch = Stopwatch.StartNew();

        var signalled = await handle.WaitOneAsync(TimeSpan.FromSeconds(10), cts.Token);

        signalled.Should().BeFalse();
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task OneSignal_WakesOneWaiter()
    {
        using var handle = new AutoResetEvent(false);
        var waits = Enumerable.Range(0, 2).Select(_ => handle.WaitOneAsync(TimeSpan.FromSeconds(5), CancellationToken.None)).ToArray();

        handle.Set();
        await Task.WhenAny(waits).WaitAsync(TimeSpan.FromSeconds(2));
        await Task.Delay(200);

        waits.Count(x => x.IsCompleted).Should().Be(1, "an auto-reset release wakes one waiter, as before");
        handle.Set();
        (await Task.WhenAll(waits).WaitAsync(TimeSpan.FromSeconds(2))).Should().AllSatisfy(x => x.Should().BeTrue());
    }
}
