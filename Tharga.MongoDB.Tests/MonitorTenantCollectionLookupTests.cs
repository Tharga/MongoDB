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
/// #231: <see cref="IDatabaseMonitor.GetInstanceAsync"/> checked that a collection exists in the configuration's
/// default database, not in the collection's own. A collection in a tenant database (one named from a
/// <see cref="DatabaseContext.DatabasePart"/>) was dropped from the monitor and lost its Clean status.
/// Runs against the local MongoDB through a real host with the monitor on.
/// </summary>
[Collection("Sequential")]
[Trait("Category", "Database")]
public class MonitorTenantCollectionLookupTests : IDisposable
{
    private const string Tenant = "A";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private readonly string _tag = Guid.NewGuid().ToString("N")[..8];
    private IHost _host;

    private string Prefix => $"Tharga_Lookup_{_tag}";
    private string TenantDatabase => $"{Prefix}_{Tenant}";

    public record TenantLookupEntity : EntityBase
    {
        public string Data { get; init; }
    }

    public class TenantLookupCollection : DiskRepositoryCollectionBase<TenantLookupEntity>
    {
        public TenantLookupCollection(IMongoDbServiceFactory mongoDbServiceFactory, ILogger<TenantLookupCollection> logger, DatabaseContext databaseContext)
            : base(mongoDbServiceFactory, logger, databaseContext)
        {
        }
    }

    public record TenantLookupStaticEntity : EntityBase;

    /// <summary>
    /// Not used by the tests. The monitor resolves dynamic registrations only for configurations that have a static
    /// collection, so a host with nothing else registered lists every dynamic collection as not in code.
    /// </summary>
    public class TenantLookupStaticCollection : DiskRepositoryCollectionBase<TenantLookupStaticEntity>
    {
        public TenantLookupStaticCollection(IMongoDbServiceFactory mongoDbServiceFactory, ILogger<TenantLookupStaticCollection> logger)
            : base(mongoDbServiceFactory, logger)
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
            o.RegisterCollections = [new CollectionType<TenantLookupCollection>(), new CollectionType<TenantLookupStaticCollection>()];
            o.Monitor.Enabled = true;
            o.ConnectionStringLoader = (_, _) => Task.FromResult<ConnectionString>($"mongodb://localhost:27017/{Prefix}{{part}}");
        });
        _host = builder.Build();
        _host.UseMongoDB(o => { o.WaitToComplete = true; });
        return _host.Services;
    }

    private static Task AddAsync(IServiceProvider sp, string part)
    {
        var collection = sp.GetRequiredService<ICollectionProvider>().GetCollection<TenantLookupCollection, TenantLookupEntity, ObjectId>(part == null ? null : new DatabaseContext { DatabasePart = part });
        return collection.AddAsync(new TenantLookupEntity { Id = ObjectId.GenerateNewId(), Data = "x" });
    }

    private static async Task<CollectionInfo> FindAsync(IDatabaseMonitor monitor, string databaseName)
    {
        var all = await monitor.GetInstancesAsync(false, nameof(TenantLookupEntity)).ToArrayAsync();
        return all.FirstOrDefault(x => x.DatabaseName == databaseName);
    }

    /// <summary>
    /// The monitor learns of a collection from its first use, and matches it to its registered type a moment later;
    /// wait until it lists it as that type.
    /// </summary>
    private static async Task<CollectionInfo> ListedAsync(IDatabaseMonitor monitor, string databaseName)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (true)
        {
            var entry = await FindAsync(monitor, databaseName);
            if (entry?.Registration == Registration.Dynamic) return entry;
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"The monitor never listed the collection in {databaseName} as {Registration.Dynamic} (last: {entry?.Registration.ToString() ?? "not listed"}).");
            await Task.Delay(50);
        }
    }

    private static void DropCollection(string databaseName)
    {
        new MongoClient("mongodb://localhost:27017").GetDatabase(databaseName).DropCollection(nameof(TenantLookupEntity));
    }

    [Fact]
    public async Task GetInstance_TenantCollectionAfterClean_ReturnsItWithItsClean()
    {
        //Arrange
        var sp = Start();
        var monitor = sp.GetRequiredService<IDatabaseMonitor>();
        await AddAsync(sp, Tenant);
        var entry = await ListedAsync(monitor, TenantDatabase);
        var clean = await monitor.CleanAsync(entry, false);

        //Act
        var result = await monitor.GetInstanceAsync(entry);

        //Assert
        result.Should().NotBeNull();
        result.Clean.Should().NotBeNull();
        result.Clean.CleanedAt.Should().BeCloseTo(clean.CleanedAt, TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task List_AfterGetInstanceOfTenantCollection_StillHasItWithItsClean()
    {
        //Arrange
        var sp = Start();
        var monitor = sp.GetRequiredService<IDatabaseMonitor>();
        await AddAsync(sp, Tenant);
        var entry = await ListedAsync(monitor, TenantDatabase);
        await monitor.CleanAsync(entry, false);
        await monitor.GetInstanceAsync(entry);

        //Act
        var result = await FindAsync(monitor, TenantDatabase);

        //Assert
        result.Should().NotBeNull();
        result.Clean.Should().NotBeNull();
    }

    [Fact]
    public async Task GetInstance_TenantCollectionDropped_ReturnsNullEvenWhenTheDefaultDatabaseHasTheName()
    {
        //Arrange
        var sp = Start();
        var monitor = sp.GetRequiredService<IDatabaseMonitor>();
        await AddAsync(sp, null);
        await AddAsync(sp, Tenant);
        var entry = await ListedAsync(monitor, TenantDatabase);
        DropCollection(TenantDatabase);

        //Act
        var result = await monitor.GetInstanceAsync(entry);

        //Assert
        result.Should().BeNull();
    }

    [Fact]
    public async Task GetInstance_DefaultDatabaseCollectionAfterClean_ReturnsItWithItsClean()
    {
        //Arrange
        var sp = Start();
        var monitor = sp.GetRequiredService<IDatabaseMonitor>();
        await AddAsync(sp, null);
        var entry = await ListedAsync(monitor, Prefix);
        var clean = await monitor.CleanAsync(entry, false);

        //Act
        var result = await monitor.GetInstanceAsync(entry);

        //Assert
        result.Should().NotBeNull();
        result.Clean.Should().NotBeNull();
        result.Clean.CleanedAt.Should().BeCloseTo(clean.CleanedAt, TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task GetInstance_DefaultDatabaseCollectionDropped_ReturnsNull()
    {
        //Arrange
        var sp = Start();
        var monitor = sp.GetRequiredService<IDatabaseMonitor>();
        await AddAsync(sp, null);
        var entry = await ListedAsync(monitor, Prefix);
        DropCollection(Prefix);

        //Act
        var result = await monitor.GetInstanceAsync(entry);

        //Assert
        result.Should().BeNull();
    }

    public void Dispose()
    {
        _host?.Dispose();
        var client = new MongoClient("mongodb://localhost:27017");
        client.DropDatabase(Prefix);
        client.DropDatabase(TenantDatabase);
    }
}
