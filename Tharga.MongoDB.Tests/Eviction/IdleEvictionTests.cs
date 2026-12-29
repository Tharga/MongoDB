using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Tharga.MongoDB.Configuration;
using Tharga.MongoDB.Internals;
using Tharga.MongoDB.Tests.Support;
using Xunit;

// ReSharper disable AccessToDisposedClosure -- the lambdas run and finish inside the using scope
namespace Tharga.MongoDB.Tests.Eviction;

/// <summary>
/// #184: the clock and sweep gate behind <see cref="DatabaseOptions.DynamicCollectionIdleTime"/>.
/// </summary>
public class IdleEvictionTests
{
    private readonly ManualTimeProvider _clock = new();

    [Fact]
    public void Option_DefaultsToOneHour()
    {
        new DatabaseOptions().DynamicCollectionIdleTime.Should().Be(TimeSpan.FromHours(1));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-5)]
    public void IdleTime_NullZeroOrNegative_TurnsEvictionOff(int? minutes)
    {
        var sut = new IdleEviction(minutes == null ? null : TimeSpan.FromMinutes(minutes.Value), _clock);
        var lastUsed = sut.Now();
        var gate = sut.CreateGate();
        gate.TryOpen();

        _clock.Advance(TimeSpan.FromDays(30));

        sut.Enabled.Should().BeFalse();
        sut.IsIdle(lastUsed).Should().BeFalse();
        gate.TryOpen().Should().BeFalse();
    }

    [Fact]
    public void IsIdle_OnlyOnceTheIdleTimeHasPassed()
    {
        var sut = new IdleEviction(TimeSpan.FromMinutes(10), _clock);
        var lastUsed = sut.Now();

        _clock.Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromSeconds(1));
        var before = sut.IsIdle(lastUsed);
        _clock.Advance(TimeSpan.FromSeconds(2));
        var after = sut.IsIdle(lastUsed);

        before.Should().BeFalse();
        after.Should().BeTrue();
    }

    [Theory]
    [InlineData(10, 10)]
    [InlineData(60, 60)]
    [InlineData(3600, 60)]
    public void SweepInterval_IsTheIdleTime_AtMostOneMinute(int idleSeconds, int expectedSeconds)
    {
        new IdleEviction(TimeSpan.FromSeconds(idleSeconds), _clock).SweepInterval.Should().Be(TimeSpan.FromSeconds(expectedSeconds));
    }

    [Fact]
    public void Gate_OpensOncePerSweepInterval()
    {
        var gate = new IdleEviction(TimeSpan.FromHours(1), _clock).CreateGate();

        var first = gate.TryOpen();
        _clock.Advance(TimeSpan.FromSeconds(59));
        var beforeInterval = gate.TryOpen();
        _clock.Advance(TimeSpan.FromSeconds(2));
        var afterInterval = gate.TryOpen();
        var again = gate.TryOpen();
        _clock.Advance(TimeSpan.FromSeconds(61));
        var nextInterval = gate.TryOpen();

        first.Should().BeFalse("the first call starts the interval");
        beforeInterval.Should().BeFalse();
        afterInterval.Should().BeTrue();
        again.Should().BeFalse("it opened a moment ago");
        nextInterval.Should().BeTrue();
    }

    [Fact]
    public async Task Gate_OpensForOneCaller_WhenManyAskAtOnce()
    {
        var gate = new IdleEviction(TimeSpan.FromHours(1), _clock).CreateGate();
        gate.TryOpen();
        _clock.Advance(TimeSpan.FromMinutes(2));
        using var start = new ManualResetEventSlim(false);

        var callers = Enumerable.Range(0, 32).Select(_ => Task.Run(() => { start.Wait(); return gate.TryOpen(); })).ToArray();
        start.Set();
        var results = await Task.WhenAll(callers);

        results.Count(x => x).Should().Be(1);
    }

    [Fact]
    public void Option_FromAppSettings_SetsTheIdleTime()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string> { { "MongoDB:DynamicCollectionIdleTime", "00:10:00" } }).Build();
        var services = new ServiceCollection().AddLogging();
        services.AddMongoDB(config, o =>
        {
            o.AutoRegisterRepositories = false;
            o.AutoRegisterCollections = false;
        });

        var sut = services.BuildServiceProvider().GetRequiredService<IdleEviction>();

        sut.IdleTime.Should().Be(TimeSpan.FromMinutes(10));
    }

    [Fact]
    public void Option_SetToNull_TurnsEvictionOff()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddMongoDB(new ConfigurationBuilder().Build(), o =>
        {
            o.AutoRegisterRepositories = false;
            o.AutoRegisterCollections = false;
            o.DynamicCollectionIdleTime = null;
        });

        var sut = services.BuildServiceProvider().GetRequiredService<IdleEviction>();

        sut.Enabled.Should().BeFalse();
    }
}
