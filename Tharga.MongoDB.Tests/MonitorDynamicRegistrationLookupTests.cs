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
using Tharga.MongoDB.Disk;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// #234: the monitor learned the registered dynamic collections only for configurations that have a static collection.
/// A host with no static collection listed every collection as not in code, and in a configuration without a static
/// collection a dynamic collection seen only by a database scan was not in code either. Runs against the local MongoDB
/// through a real host with the monitor on.
/// </summary>
[Collection("Sequential")]
[Trait("Category", "Database")]
public class MonitorDynamicRegistrationLookupTests : IDisposable
{
    private const string DefaultConfiguration = "Default";
    private const string SecondConfiguration = "Second";

    private readonly string _tag = Guid.NewGuid().ToString("N")[..8];
    private IHost _host;

    private string Prefix => $"Tharga_DynLookup_{_tag}";
    private string SecondDatabase => $"{Prefix}_Second";

    public record DynamicLookupEntity : EntityBase
    {
        public string Data { get; init; }
    }

    public class DynamicLookupCollection : DiskRepositoryCollectionBase<DynamicLookupEntity>
    {
        public DynamicLookupCollection(IMongoDbServiceFactory mongoDbServiceFactory, ILogger<DynamicLookupCollection> logger, DatabaseContext databaseContext)
            : base(mongoDbServiceFactory, logger, databaseContext)
        {
        }
    }

    public record DynamicLookupStaticEntity : EntityBase;

    public class DynamicLookupStaticCollection : DiskRepositoryCollectionBase<DynamicLookupStaticEntity>
    {
        public DynamicLookupStaticCollection(IMongoDbServiceFactory mongoDbServiceFactory, ILogger<DynamicLookupStaticCollection> logger)
            : base(mongoDbServiceFactory, logger)
        {
        }
    }

    /// <summary>
    /// Starts a host whose default configuration is the database <see cref="Prefix"/>, with the dynamic collection
    /// registered, the static one when <paramref name="withStatic"/>, and any further connection strings.
    /// </summary>
    private IServiceProvider Start(bool withStatic, params (string Name, string Value)[] connectionStrings)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Logging.ClearProviders();
        var values = new Dictionary<string, string> { [$"ConnectionStrings:{DefaultConfiguration}"] = $"mongodb://localhost:27017/{Prefix}" };
        foreach (var (name, value) in connectionStrings) values[$"ConnectionStrings:{name}"] = value;
        builder.Configuration.AddInMemoryCollection(values);
        builder.AddMongoDB(o =>
        {
            o.AutoRegisterRepositories = false;
            o.AutoRegisterCollections = false;
            o.RegisterCollections = withStatic
                ? [new CollectionType<DynamicLookupCollection>(), new CollectionType<DynamicLookupStaticCollection>()]
                : [new CollectionType<DynamicLookupCollection>()];
            o.Monitor.Enabled = true;
        });
        _host = builder.Build();
        _host.UseMongoDB(o =>
        {
            o.WaitToComplete = true;
            //NOTE: A connection string that is not MongoDB's never connects; start anyway, at once.
            o.StartupConnectivity = StartupConnectivityMode.Degrade;
            o.StartupConnectivityRetryCount = 1;
        });
        return _host.Services;
    }

    private static Task AddAsync(IServiceProvider sp)
    {
        var collection = sp.GetRequiredService<ICollectionProvider>().GetCollection<DynamicLookupCollection, DynamicLookupEntity, ObjectId>();
        return collection.AddAsync(new DynamicLookupEntity { Id = ObjectId.GenerateNewId(), Data = "x" });
    }

    /// <summary>Creates the collection, under the dynamic collection's default name, without going through the code.</summary>
    private static Task AddDirectlyAsync(string databaseName)
    {
        return new MongoClient("mongodb://localhost:27017").GetDatabase(databaseName)
            .GetCollection<BsonDocument>(nameof(DynamicLookupEntity))
            .InsertOneAsync(new BsonDocument { { "Data", "x" } });
    }

    private CollectionFingerprint Fingerprint() => new()
    {
        ConfigurationName = DefaultConfiguration,
        DatabaseName = Prefix,
        CollectionName = nameof(DynamicLookupEntity),
    };

    private static async Task<CollectionInfo> ScanAsync(IDatabaseMonitor monitor, string databaseName)
    {
        var all = await monitor.GetInstancesAsync(false, nameof(DynamicLookupEntity)).ToArrayAsync();
        return all.FirstOrDefault(x => x.DatabaseName == databaseName && x.CollectionName == nameof(DynamicLookupEntity));
    }

    [Fact]
    public async Task GetInstance_NoStaticCollection_ReturnsTheUsedCollectionAsDynamic()
    {
        //Arrange
        var sp = Start(withStatic: false);
        var monitor = sp.GetRequiredService<IDatabaseMonitor>();
        await AddAsync(sp);

        //Act
        var result = await monitor.GetInstanceAsync(Fingerprint());

        //Assert
        result.Should().NotBeNull();
        result.Registration.Should().Be(Registration.Dynamic);
        result.CollectionType.Should().Be(typeof(DynamicLookupCollection));
    }

    [Fact]
    public async Task Clean_NoStaticCollection_CleansTheUsedCollection()
    {
        //Arrange
        var sp = Start(withStatic: false);
        var monitor = sp.GetRequiredService<IDatabaseMonitor>();
        await AddAsync(sp);
        var entry = await monitor.GetInstanceAsync(Fingerprint());

        //Act
        var result = await monitor.CleanAsync(entry, false);

        //Assert
        result.Should().NotBeNull();
    }

    [Fact]
    public async Task Scan_CollectionInConfigurationWithoutStatic_ListsItAsDynamic()
    {
        //Arrange
        var sp = Start(withStatic: true, (SecondConfiguration, $"mongodb://localhost:27017/{SecondDatabase}"));
        var monitor = sp.GetRequiredService<IDatabaseMonitor>();
        await AddDirectlyAsync(SecondDatabase);

        //Act
        var result = await ScanAsync(monitor, SecondDatabase);

        //Assert
        result.Should().NotBeNull();
        result.ConfigurationName.Value.Should().Be(SecondConfiguration);
        result.Registration.Should().Be(Registration.Dynamic);
        result.CollectionType.Should().Be(typeof(DynamicLookupCollection));
    }

    /// <summary>Pin: the configuration with the static collection already worked.</summary>
    [Fact]
    public async Task Scan_CollectionInConfigurationWithStatic_ListsItAsDynamic()
    {
        //Arrange
        var sp = Start(withStatic: true, (SecondConfiguration, $"mongodb://localhost:27017/{SecondDatabase}"));
        var monitor = sp.GetRequiredService<IDatabaseMonitor>();
        await AddDirectlyAsync(Prefix);

        //Act
        var result = await ScanAsync(monitor, Prefix);

        //Assert
        result.Should().NotBeNull();
        result.Registration.Should().Be(Registration.Dynamic);
        result.CollectionType.Should().Be(typeof(DynamicLookupCollection));
    }

    /// <summary>
    /// A connection string that is not MongoDB's cannot build a collection. Its configuration is skipped; the others
    /// are still learned.
    /// </summary>
    [Fact]
    public async Task GetInstance_NonMongoConnectionString_StillReturnsTheUsedCollectionAsDynamic()
    {
        //Arrange
        var sp = Start(withStatic: false, ("Other", "Server=localhost;Database=Other;Trusted_Connection=True;"));
        var monitor = sp.GetRequiredService<IDatabaseMonitor>();
        await AddAsync(sp);

        //Act
        var result = await monitor.GetInstanceAsync(Fingerprint());

        //Assert
        result.Should().NotBeNull();
        result.Registration.Should().Be(Registration.Dynamic);
    }

    public void Dispose()
    {
        _host?.Dispose();
        var client = new MongoClient("mongodb://localhost:27017");
        client.DropDatabase(Prefix);
        client.DropDatabase(SecondDatabase);
    }
}
