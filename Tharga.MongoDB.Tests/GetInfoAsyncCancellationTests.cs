using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;
using Moq;
using Tharga.MongoDB.Atlas;
using Tharga.MongoDB.Configuration;
using Tharga.MongoDB.Internals;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// Coverage for GitHub issue #195. <see cref="IMongoDbService.GetInfoAsync"/> counted collections with the
/// synchronous <c>ListCollections</c>, so it held its thread for the whole server round trip and returned its
/// <see cref="Task"/> only afterwards. A health check could not bound it with a deadline.
/// These tests point the service at a closed local port, so they need no server and run in CI.
/// </summary>
public class GetInfoAsyncCancellationTests
{
    [Fact]
    public async Task GetInfoAsync_WhenTheServerDoesNotAnswer_ReturnsItsTaskBeforeTheRoundTrip()
    {
        //Arrange
        var sut = CreateService(serverSelectionTimeout: TimeSpan.FromSeconds(2));
        var stopwatch = Stopwatch.StartNew();

        //Act
        var task = sut.GetInfoAsync(false);
        var returnedAfter = stopwatch.Elapsed;
        var info = await task;

        //Assert
        returnedAfter.Should().BeLessThan(TimeSpan.FromSeconds(1), "the caller must get the Task before the server round trip, or WaitAsync cannot bound it");
        info.CanConnect.Should().BeFalse();
    }

    [Fact]
    public async Task GetInfoAsync_CancelledBeforeTheServerAnswers_ComesBackPromptlyAsUnreachableWithoutThrowing()
    {
        //Arrange
        var sut = CreateService(serverSelectionTimeout: TimeSpan.FromSeconds(30));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var stopwatch = Stopwatch.StartNew();

        //Act
        var info = await sut.GetInfoAsync(false, cancellation.Token);

        //Assert
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5), "the token must reach the driver instead of waiting out the 30 s server selection");
        info.CanConnect.Should().BeFalse();
        info.Message.Should().StartWith("Cancelled before");
    }

    [Fact]
    public async Task GetInfoAsync_CancelledWhileTheFirewallStepHangs_ComesBackPromptly()
    {
        //Arrange
        var firewall = new Mock<IMongoDbFirewallStateService>();
        firewall.Setup(x => x.AssureFirewallAccessAsync(It.IsAny<MongoDbApiAccess>(), It.IsAny<bool>())).Returns(new ValueTask<string>(new TaskCompletionSource<string>().Task));
        var sut = CreateService(serverSelectionTimeout: TimeSpan.FromSeconds(30), host: "127.0.0.1", firewall: firewall.Object);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var stopwatch = Stopwatch.StartNew();

        //Act
        var info = await sut.GetInfoAsync(true, cancellation.Token);

        //Assert
        firewall.Verify(x => x.AssureFirewallAccessAsync(It.IsAny<MongoDbApiAccess>(), It.IsAny<bool>()), Times.Once, "a host that is not localhost goes through the firewall step");
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
        info.CanConnect.Should().BeFalse();
        info.Message.Should().StartWith("Cancelled before");
    }

    private static IMongoDbService CreateService(TimeSpan serverSelectionTimeout, string host = "localhost", IMongoDbFirewallStateService firewall = null)
    {
        var url = new MongoUrl($"mongodb://{host}:{ClosedPort()}/t195?serverSelectionTimeoutMS={(int)serverSelectionTimeout.TotalMilliseconds}&connectTimeoutMS=500");
        var configuration = new Mock<IRepositoryConfigurationInternal>();
        configuration.Setup(x => x.GetDatabaseUrl()).Returns(url);
        configuration.Setup(x => x.GetDatabaseContext()).Returns(new DatabaseContext());
        configuration.Setup(x => x.GetConfigurationName()).Returns("Default");
        configuration.Setup(x => x.GetConfiguration()).Returns(new MongoDbConfig { AccessInfo = new MongoDbApiAccess() });
        var clientProvider = new Mock<IMongoDbClientProvider>();
        clientProvider.Setup(x => x.GetClient(It.IsAny<MongoUrl>())).Returns((MongoUrl u) => new MongoClient(MongoClientSettings.FromUrl(u)));
        firewall ??= Mock.Of<IMongoDbFirewallStateService>();
        return new MongoDbService(configuration.Object, firewall, clientProvider.Object, Mock.Of<IExecuteLimiter>(), Mock.Of<ICollectionPool>(), Mock.Of<IInitiationLibrary>(), NullLogger.Instance);
    }

    /// <summary>A port nothing listens on: bound by the OS a moment ago and released again.</summary>
    private static int ClosedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
