using System;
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
/// #235 through a real host: with the Collections tab's shared cache in use and no page open, a collection the code
/// starts to use is put in the cache. Runs against the local MongoDB.
/// </summary>
[Collection("Sequential")]
[Trait("Category", "Database")]
public class MonitorCollectionInfoCacheHostTests : IDisposable
{
    private const string DefaultConfiguration = "Default";

    private readonly string _tag = Guid.NewGuid().ToString("N")[..8];
    private IHost _host;

    private string Database => $"Tharga_InfoCache_{_tag}";

    public record InfoCacheEntity : EntityBase
    {
        public string Data { get; init; }
    }

    public class InfoCacheCollection : DiskRepositoryCollectionBase<InfoCacheEntity>
    {
        public InfoCacheCollection(IMongoDbServiceFactory mongoDbServiceFactory, ILogger<InfoCacheCollection> logger, DatabaseContext databaseContext)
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
            o.RegisterCollections = [new CollectionType<InfoCacheCollection>()];
            o.Monitor.Enabled = true;
            o.ConnectionStringLoader = (_, _) => Task.FromResult<ConnectionString>($"mongodb://localhost:27017/{Database}");
        });
        _host = builder.Build();
        _host.UseMongoDB(o => { o.WaitToComplete = true; });
        return _host.Services;
    }

    private CollectionInfo Existing() => new()
    {
        ConfigurationName = DefaultConfiguration,
        DatabaseName = Database,
        CollectionName = "Existing",
        Server = "localhost",
        Registration = Registration.NotInCode,
        EntityTypes = [],
        CollectionType = null,
    };

    [Fact]
    public async Task UseCollection_CacheInUseAndNoPageOpen_PutsItInTheCache()
    {
        //Arrange
        var sp = Start();
        var cache = sp.GetRequiredService<CollectionInfoCache>();
        cache.Upsert(Existing());
        var collection = sp.GetRequiredService<ICollectionProvider>().GetCollection<InfoCacheCollection, InfoCacheEntity, ObjectId>();
        var key = new CollectionFingerprint { ConfigurationName = DefaultConfiguration, DatabaseName = Database, CollectionName = nameof(InfoCacheEntity) }.Key;

        //Act
        await collection.AddAsync(new InfoCacheEntity { Id = ObjectId.GenerateNewId(), Data = "x" });

        //Assert
        cache.TryGet(key, out var entry).Should().BeTrue();
        entry.Info.Registration.Should().Be(Registration.Dynamic);
    }

    public void Dispose()
    {
        _host?.Dispose();
        new MongoClient("mongodb://localhost:27017").DropDatabase(Database);
    }
}
