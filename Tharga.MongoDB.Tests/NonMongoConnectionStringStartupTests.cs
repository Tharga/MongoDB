using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Tharga.MongoDB.Configuration;
using Tharga.MongoDB.HealthChecks;
using Tharga.MongoDB.Tests.Support;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// #239: the default configuration set to a SQL Server connection string, password included. The string cannot be
/// parsed, so nothing connects and no database is needed. The startup check still reports the configuration as
/// unreachable (a string under the default name is meant for MongoDB), but neither its result, the health check, the
/// startup failure, the logs nor the action events may carry the string.
/// </summary>
[Collection("Sequential")]
public class NonMongoConnectionStringStartupTests : IDisposable
{
    private const string Secret = "Secret239";
    private const string SqlServer = "Server=localhost;Database=Other;User Id=sa;Password=" + Secret + ";";

    private readonly CapturingLogger _logger = new();
    private readonly List<string> _actionEvents = [];
    private IHost _host;

    private IHost Start(StartupConnectivityMode mode)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new CapturingLoggerProvider(_logger));
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string> { ["ConnectionStrings:Default"] = SqlServer });
        builder.AddMongoDB(o =>
        {
            o.AutoRegisterRepositories = false;
            o.AutoRegisterCollections = false;
            o.Monitor.Enabled = false;
            o.ActionEvent = e =>
            {
                lock (_actionEvents) _actionEvents.Add($"{e.Action.Message} {e.Action.Exception}");
            };
        });
        _host = builder.Build();
        _host.UseMongoDB(o =>
        {
            o.WaitToComplete = true;
            o.Logger = _logger;
            o.StartupConnectivity = mode;
            o.StartupConnectivityRetryCount = 1;
        });
        return _host;
    }

    private string[] ActionEvents()
    {
        lock (_actionEvents) return _actionEvents.ToArray();
    }

    [Fact]
    public void StartupCheck_ReportsTheDefault_WithoutTheConnectionString()
    {
        //Arrange
        var host = Start(StartupConnectivityMode.Degrade);

        //Act
        var connection = host.Services.GetRequiredService<IMongoDbConnectivityState>().Connections.Single();

        //Assert
        connection.ConfigurationName.Should().Be("Default");
        connection.CanConnect.Should().BeFalse();
        connection.Message.Should().NotBeNullOrEmpty().And.NotContain(Secret);
    }

    [Fact]
    public void Startup_LogsAndActionEvents_HoldNoConnectionString()
    {
        //Arrange
        Start(StartupConnectivityMode.Degrade);

        //Act
        var logged = _logger.Entries;
        var events = ActionEvents();

        //Assert
        logged.Should().NotBeEmpty("the startup check reports the unreachable configuration");
        logged.Should().NotContain(x => x.Contains(Secret));
        events.Should().NotContain(x => x.Contains(Secret));
    }

    [Fact]
    public async Task HealthCheck_ReportsTheDefault_WithoutTheConnectionString()
    {
        //Arrange
        var host = Start(StartupConnectivityMode.Degrade);
        var check = new MongoDbHealthCheck(host.Services.GetRequiredService<IMongoDbConnectivityState>());
        var context = new HealthCheckContext { Registration = new HealthCheckRegistration("mongodb", check, HealthStatus.Unhealthy, null) };

        //Act
        var result = await check.CheckHealthAsync(context);

        //Assert
        result.Status.Should().Be(HealthStatus.Unhealthy);
        result.Description.Should().NotContain(Secret);
        result.Data.Values.Select(x => x?.ToString()).Should().NotContain(x => x != null && x.Contains(Secret));
    }

    [Fact]
    public void FailFast_StopsTheStartup_WithoutTheConnectionString()
    {
        //Arrange
        var act = () => Start(StartupConnectivityMode.FailFast);

        //Act & Assert
        var exception = act.Should().Throw<MongoStartupConnectivityException>().Which;
        exception.ToString().Should().NotContain(Secret);
        exception.Failure.Summary.Should().NotContain(Secret);
        _logger.Entries.Should().NotContain(x => x.Contains(Secret));
    }

    public void Dispose()
    {
        _host?.Dispose();
    }
}
