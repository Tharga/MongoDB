using System;
using AwesomeAssertions;
using Microsoft.Extensions.Options;
using Tharga.MongoDB.Configuration;
using Tharga.MongoDB.Disk;
using Tharga.MongoDB.Internals;
using Tharga.MongoDB.Tests.Support;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// Coverage for GitHub issue #205. Under <see cref="CallRecordingLevel.WhenConsumed"/> the start and the end of a call
/// were gated separately, so a call recorded at start whose end came after consumption stopped was never removed
/// from the in-flight list.
/// </summary>
public class WhenConsumedRecordingTests
{
    private static readonly CollectionFingerprint Fingerprint = new() { ConfigurationName = "cfg", DatabaseName = "db", CollectionName = "Orders" };

    [Fact]
    public void CallStartedWhileConsumed_EndingAfterConsumptionStopped_LeavesTheInFlightList()
    {
        //Arrange
        var (factory, state, library) = Create(consumed: true);
        var callKey = Guid.NewGuid();
        factory.OnCallStart(this, new CallStartEventArgs(callKey, Fingerprint, "GetAsync", Operation.Read));
        library.InFlightCount.Should().Be(1);

        //Act
        state.CallsConsumed = false;
        factory.OnCallEnd(this, new CallEndEventArgs(callKey, TimeSpan.FromMilliseconds(5), null, 1));

        //Assert
        library.InFlightCount.Should().Be(0);
    }

    [Fact]
    public void CallStartedWhileConsumed_IntermediateEndAfterConsumptionStopped_KeepsItInFlightUntilTheFinalEnd()
    {
        //Arrange
        var (factory, state, library) = Create(consumed: true);
        var callKey = Guid.NewGuid();
        factory.OnCallStart(this, new CallStartEventArgs(callKey, Fingerprint, "GetAsync", Operation.Read));
        state.CallsConsumed = false;

        //Act
        factory.OnCallEnd(this, new CallEndEventArgs(callKey, TimeSpan.FromMilliseconds(5), null, 1, final: false));
        var afterIntermediate = library.InFlightCount;
        factory.OnCallEnd(this, new CallEndEventArgs(callKey, TimeSpan.FromMilliseconds(9), null, 2));

        //Assert
        afterIntermediate.Should().Be(1);
        library.InFlightCount.Should().Be(0);
    }

    [Fact]
    public void CallNeverRecorded_EndWhileIdle_IsStillDropped()
    {
        //Arrange
        var (factory, _, _) = Create(consumed: false);
        var ends = 0;
        factory.CallEndEvent += (_, _) => ends++;
        var callKey = Guid.NewGuid();
        factory.OnCallStart(this, new CallStartEventArgs(callKey, Fingerprint, "GetAsync", Operation.Read));

        //Act
        factory.OnCallEnd(this, new CallEndEventArgs(callKey, TimeSpan.FromMilliseconds(5), null, 1));

        //Assert
        ends.Should().Be(0, "an idle WhenConsumed process must not pay for calls nothing consumes");
    }

    [Fact]
    public void CallStartedWhileConsumed_EndAfterConsumptionStopped_DropsTheStepTimeline()
    {
        //Arrange
        var (factory, state, _) = Create(consumed: true);
        CallEndEventArgs delivered = null;
        factory.CallEndEvent += (_, e) => delivered = e;
        var callKey = Guid.NewGuid();
        factory.OnCallStart(this, new CallStartEventArgs(callKey, Fingerprint, "GetAsync", Operation.Read));
        state.CallsConsumed = false;

        //Act
        factory.OnCallEnd(this, new CallEndEventArgs(callKey, TimeSpan.FromMilliseconds(5), null, 1, steps: [new CallStepInfo { Step = "Fetch", Delta = TimeSpan.FromMilliseconds(5) }]));

        //Assert
        delivered.Should().NotBeNull();
        delivered.Steps.Should().BeEmpty();
    }

    private static (MongoDbServiceFactory Factory, MonitorRecordingState State, CallLibrary Library) Create(bool consumed)
    {
        var factory = (MongoDbServiceFactory)TestMongoDbServiceFactory.Build("Unused", new InitiationLibrary());
        var state = new MonitorRecordingState { Level = CallRecordingLevel.WhenConsumed, CallsConsumed = consumed };
        factory.RecordingState = state;
        var library = new CallLibrary(Options.Create(new DatabaseOptions()));
        factory.CallStartEvent += (_, e) => library.StartCall(e);
        factory.CallEndEvent += (_, e) => library.EndCall(e);
        return (factory, state, library);
    }
}
