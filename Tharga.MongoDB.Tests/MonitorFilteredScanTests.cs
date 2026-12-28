using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using Tharga.MongoDB.Configuration;
using Tharga.MongoDB.Disk;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// #236: <see cref="IDatabaseMonitor.GetInstancesAsync"/> with a text filter. A full scan also required the database
/// name to contain the filter, and any filtered scan made the monitor forget the collections it filtered out. Runs
/// against the local MongoDB through a real host with the monitor on.
/// </summary>
[Collection("Sequential")]
[Trait("Category", "Database")]
public class MonitorFilteredScanTests : IDisposable
{
    private const string OwnName = "OwnNamed";

    private readonly string _tag = Guid.NewGuid().ToString("N")[..8];
    private IHost _host;

    /// <summary>Holds neither collection's name.</summary>
    private string Database => $"Tharga_FScan_{_tag}";

    public record FilteredScanEntity : EntityBase
    {
        public string Data { get; init; }
    }

    public class FilteredScanCollection : DiskRepositoryCollectionBase<FilteredScanEntity>
    {
        public FilteredScanCollection(IMongoDbServiceFactory mongoDbServiceFactory, ILogger<FilteredScanCollection> logger, DatabaseContext databaseContext)
            : base(mongoDbServiceFactory, logger, databaseContext)
        {
        }
    }

    private IServiceProvider Start()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Logging.ClearProviders();
        builder.AddMongoDB(o =>
        {
            o.AutoRegisterRepositories = false;
            o.AutoRegisterCollections = false;
            o.RegisterCollections = [new CollectionType<FilteredScanCollection>()];
            o.Monitor.Enabled = true;
            o.ConnectionStringLoader = (_, _) => Task.FromResult<ConnectionString>($"mongodb://localhost:27017/{Database}");
        });
        _host = builder.Build();
        _host.UseMongoDB(o => { o.WaitToComplete = true; });
        return _host.Services;
    }

    /// <summary>Uses the collection under its default name, or under <paramref name="collectionName"/>.</summary>
    private static Task AddAsync(IServiceProvider sp, string collectionName = null)
    {
        var collection = sp.GetRequiredService<ICollectionProvider>().GetCollection<FilteredScanCollection, FilteredScanEntity, ObjectId>(collectionName == null ? null : new DatabaseContext { CollectionName = collectionName });
        return collection.AddAsync(new FilteredScanEntity { Id = ObjectId.GenerateNewId(), Data = "x" });
    }

    private async Task<CollectionInfo[]> ScanAsync(IDatabaseMonitor monitor, bool fullDatabaseScan, string filter)
    {
        var all = await monitor.GetInstancesAsync(fullDatabaseScan, filter).ToArrayAsync();
        return all.Where(x => x.DatabaseName == Database).ToArray();
    }

    [Fact]
    public async Task FullScan_FilterMatchesTheCollectionNameOnly_ReturnsTheCollection()
    {
        //Arrange
        var sp = Start();
        var monitor = sp.GetRequiredService<IDatabaseMonitor>();
        await AddAsync(sp);

        //Act
        var result = await ScanAsync(monitor, true, nameof(FilteredScanEntity));

        //Assert
        result.Select(x => x.CollectionName).Should().BeEquivalentTo([nameof(FilteredScanEntity)]);
    }

    [Fact]
    public async Task FilteredScan_OtherCollectionWithItsOwnName_IsStillDynamicAfterwards()
    {
        //Arrange
        var sp = Start();
        var monitor = sp.GetRequiredService<IDatabaseMonitor>();
        await AddAsync(sp);
        await AddAsync(sp, OwnName);
        var before = (await ScanAsync(monitor, false, null)).Single(x => x.CollectionName == OwnName);
        before.Registration.Should().Be(Registration.Dynamic);
        await ScanAsync(monitor, false, nameof(FilteredScanEntity));

        //Act
        var result = (await ScanAsync(monitor, false, null)).Single(x => x.CollectionName == OwnName);

        //Assert
        result.Registration.Should().Be(Registration.Dynamic);
        result.EntityTypes.Should().Contain(nameof(FilteredScanEntity));
    }

    /// <summary>Pin: a normal scan applies the filter to collection names.</summary>
    [Fact]
    public async Task Scan_WithFilter_ReturnsOnlyTheCollectionsWhoseNameContainsIt()
    {
        //Arrange
        var sp = Start();
        var monitor = sp.GetRequiredService<IDatabaseMonitor>();
        await AddAsync(sp);
        await AddAsync(sp, OwnName);

        //Act
        var result = await ScanAsync(monitor, false, OwnName);

        //Assert
        result.Select(x => x.CollectionName).Should().BeEquivalentTo([OwnName]);
    }

    public void Dispose()
    {
        _host?.Dispose();
        new MongoClient("mongodb://localhost:27017").DropDatabase(Database);
    }
}
