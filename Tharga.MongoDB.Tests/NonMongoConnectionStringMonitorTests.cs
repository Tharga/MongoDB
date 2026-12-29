using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using Tharga.MongoDB.Configuration;
using Tharga.MongoDB.Tests.Support;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// #239: a host with MongoDB as its default configuration and another connection string beside it. A SQL Server
/// string there stopped the startup under <c>FailFast</c> and made the monitor's listing fail; a malformed MongoDB
/// string under another name still stops the listing unless the scan skips it. Runs against the local MongoDB through
/// a real host with the monitor on.
/// </summary>
[Collection("Sequential")]
[Trait("Category", "Database")]
public class NonMongoConnectionStringMonitorTests : IDisposable
{
    private const string Secret = "Secret239";
    private const string SqlServer = "Server=localhost;Database=Other;User Id=sa;Password=" + Secret + ";";
    private const string CollectionName = "Items";

    private readonly string _tag = Guid.NewGuid().ToString("N")[..8];
    private readonly CapturingLogger _logger = new();
    private IHost _host;

    private string Prefix => $"Tharga_NonMongo_{_tag}";

    private IServiceProvider Start(StartupConnectivityMode mode, params (string Name, string Value)[] connectionStrings)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new CapturingLoggerProvider(_logger));
        var values = new Dictionary<string, string> { ["ConnectionStrings:Default"] = $"mongodb://localhost:27017/{Prefix}" };
        foreach (var (name, value) in connectionStrings) values[$"ConnectionStrings:{name}"] = value;
        builder.Configuration.AddInMemoryCollection(values);
        builder.AddMongoDB(o =>
        {
            o.AutoRegisterRepositories = false;
            o.AutoRegisterCollections = false;
            o.Monitor.Enabled = true;
        });
        _host = builder.Build();
        _host.UseMongoDB(o =>
        {
            o.WaitToComplete = true;
            o.Logger = _logger;
            o.StartupConnectivity = mode;
            o.StartupConnectivityRetryCount = 1;
        });
        return _host.Services;
    }

    private Task AddDirectlyAsync()
    {
        return new MongoClient("mongodb://localhost:27017").GetDatabase(Prefix)
            .GetCollection<BsonDocument>(CollectionName)
            .InsertOneAsync(new BsonDocument { { "Data", "x" } });
    }

    private async Task<CollectionInfo[]> ScanAsync(IServiceProvider sp)
    {
        var monitor = sp.GetRequiredService<IDatabaseMonitor>();
        return await monitor.GetInstancesAsync(false, CollectionName).ToArrayAsync();
    }

    [Fact]
    public void FailFast_SqlServerStringBesideMongoDb_Starts()
    {
        //Arrange
        IServiceProvider sp = null;

        //Act
        var act = () => sp = Start(StartupConnectivityMode.FailFast, ("Sql", SqlServer));

        //Assert
        act.Should().NotThrow();
        var connections = sp.GetRequiredService<IMongoDbConnectivityState>().Connections;
        connections.Select(x => x.ConfigurationName).Should().BeEquivalentTo(["Default"]);
        connections.Should().OnlyContain(x => x.CanConnect);
    }

    [Fact]
    public async Task Scan_SqlServerStringBesideMongoDb_ListsTheCollections()
    {
        //Arrange
        var sp = Start(StartupConnectivityMode.Degrade, ("Sql", SqlServer));
        await AddDirectlyAsync();

        //Act
        var result = await ScanAsync(sp);

        //Assert
        result.Should().Contain(x => x.DatabaseName == Prefix && x.CollectionName == CollectionName);
        _logger.Entries.Should().NotContain(x => x.Contains(Secret));
    }

    [Fact]
    public async Task Scan_MalformedMongoDbStringUnderAName_ListsTheOthers()
    {
        //Arrange
        var sp = Start(StartupConnectivityMode.Degrade, ("Broken", $"mongodb://user:{Secret}"));
        await AddDirectlyAsync();

        //Act
        var result = await ScanAsync(sp);

        //Assert
        result.Should().Contain(x => x.DatabaseName == Prefix && x.CollectionName == CollectionName);
        _logger.Entries.Should().NotContain(x => x.Contains(Secret));
    }

    public void Dispose()
    {
        _host?.Dispose();
        new MongoClient("mongodb://localhost:27017").DropDatabase(Prefix);
    }
}
