using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using Tharga.MongoDB.Configuration;
using Tharga.MongoDB.Disk;
using Tharga.MongoDB.Internals;
using Tharga.MongoDB.Tests.Support;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// GitHub #186: every call built its step timeline (a list, a step per stage, the driver-command text) even when the
/// recording gate then threw it away. The command monitor's TakeSince is called once per step while the timeline is
/// built, so counting it shows whether the timeline was built at all, not just whether it was delivered.
/// </summary>
[Collection("Sequential")]
public class CallStepRecordingTests : IDisposable
{
    private readonly string _databaseName = $"Tharga_MongoDb_Test_{Guid.NewGuid()}";
    private readonly MongoDbServiceFactory _factory;
    private readonly CountingCommandMonitor _commandMonitor = new();
    private readonly List<CallStartEventArgs> _starts = [];
    private readonly List<CallEndEventArgs> _ends = [];

    public CallStepRecordingTests()
    {
        _factory = (MongoDbServiceFactory)TestMongoDbServiceFactory.Build(_databaseName, new InitiationLibrary());
        _factory.CommandMonitor = _commandMonitor;
        _factory.CallStartEvent += (_, e) => { lock (_starts) _starts.Add(e); };
        _factory.CallEndEvent += (_, e) => { lock (_ends) _ends.Add(e); };
    }

    public void Dispose()
    {
        _factory.GetMongoDbService(() => null).DropDatabase(_databaseName);
    }

    // A write and a read through ExecuteAsync, and a streamed read through the cursor path.
    private static async Task RunCallsAsync(StepCollection sut)
    {
        await sut.AddAsync(new TestEntity { Id = ObjectId.GenerateNewId(), Value = "a" });
        await sut.CountAsync(x => true);
        await sut.GetAsync(x => true).ToArrayAsync();
    }

    private StepCollection Create(MonitorRecordingState state, ILogger logger = null)
    {
        _factory.RecordingState = state;
        return new StepCollection(_factory, logger);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task OnDemand_WhileIdle_BuildsNoStepsButStillReportsTheCalls()
    {
        var sut = Create(new MonitorRecordingState { Level = CallRecordingLevel.OnDemand, CallsConsumed = false });

        await RunCallsAsync(sut);

        _commandMonitor.Takes.Should().Be(0, "nothing reads the step timeline, so it must not be built");
        _starts.Should().HaveCount(3);
        _ends.Should().HaveCount(3);
        _ends.Should().AllSatisfy(e => e.Steps.Should().BeEmpty());
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task WhenConsumed_WhileIdle_BuildsNothingAndReportsNothing()
    {
        var sut = Create(new MonitorRecordingState { Level = CallRecordingLevel.WhenConsumed, CallsConsumed = false });

        await RunCallsAsync(sut);

        _commandMonitor.Takes.Should().Be(0);
        _starts.Should().BeEmpty();
        _ends.Should().BeEmpty();
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task OnDemand_WhileConsumed_DeliversTheStepTimeline()
    {
        var sut = Create(new MonitorRecordingState { Level = CallRecordingLevel.OnDemand, CallsConsumed = true });

        await RunCallsAsync(sut);

        ShouldHaveDeliveredTimelines();
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task WhenConsumed_WhileConsumed_DeliversTheStepTimeline()
    {
        var sut = Create(new MonitorRecordingState { Level = CallRecordingLevel.WhenConsumed, CallsConsumed = true });

        await RunCallsAsync(sut);

        ShouldHaveDeliveredTimelines();
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task Full_WhileIdle_DeliversTheStepTimeline()
    {
        var sut = Create(new MonitorRecordingState { Level = CallRecordingLevel.Full, CallsConsumed = false });

        await RunCallsAsync(sut);

        ShouldHaveDeliveredTimelines();
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task NoRecordingState_DeliversTheStepTimeline()
    {
        var sut = Create(null);

        await RunCallsAsync(sut);

        ShouldHaveDeliveredTimelines();
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task DebugLogging_WhileIdle_StillLogsTheStepTimings()
    {
        var logger = new DebugLogger();
        var sut = Create(new MonitorRecordingState { Level = CallRecordingLevel.OnDemand, CallsConsumed = false }, logger);

        await sut.CountAsync(x => true);

        var measured = logger.Messages.Where(x => x.StartsWith("Measured ")).ToArray();
        measured.Should().ContainSingle();
        measured[0].Should().Contain("Queue: ").And.Contain("Action: ").And.Contain("Finalize: ");
        _ends.Should().ContainSingle().Which.Steps.Should().BeEmpty("the monitor still gets no timeline while idle");
    }

    private void ShouldHaveDeliveredTimelines()
    {
        _commandMonitor.Takes.Should().BeGreaterThan(0);
        _starts.Should().HaveCount(3);
        _ends.Should().HaveCount(3);
        foreach (var end in _ends)
        {
            var steps = end.Steps.Select(x => x.Step).ToArray();
            steps.First().Should().Be("FireCallStartEvent");
            steps.Last().Should().Be("Finalize");
            steps.Should().Contain("Queue");
        }

        _ends.Count(e => e.Steps.Any(x => x.Step == "Action")).Should().Be(2, "the write and the count run through ExecuteAsync");
        _ends.Count(e => e.Steps.Any(x => x.Step == "OpenCursor")).Should().Be(1, "the streamed read opens a cursor");
    }

    private sealed class StepCollection(IMongoDbServiceFactory factory, ILogger logger)
        : DiskRepositoryCollectionBase<TestEntity, ObjectId>(factory, logger)
    {
        public override string CollectionName => "Steps";
    }

    private sealed class CountingCommandMonitor : ICommandMonitorService
    {
        private int _takes;

        public int Takes => _takes;
        public bool Enabled { get; set; } = true;

        public CommandMonitorService.CommandEntry[] TakeSince(long sinceTimestamp)
        {
            Interlocked.Increment(ref _takes);
            return [];
        }
    }

    private sealed class DebugLogger : ILogger
    {
        public List<string> Messages { get; } = [];

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
        {
            lock (Messages) Messages.Add(formatter(state, exception));
        }
    }
}
