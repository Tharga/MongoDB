using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tharga.MongoDB.Atlas;
using Tharga.MongoDB.Configuration;

namespace Tharga.MongoDB.Internals;

internal class MongoDbService : IMongoDbServiceInternal
{
    private readonly IRepositoryConfigurationInternal _configuration;
    private readonly IMongoDbFirewallStateService _mongoDbFirewallStateService;
    private readonly ILogger _logger;
    private readonly MongoClient _mongoClient;
    private readonly IMongoDatabase _mongoDatabase;
    private readonly MongoUrl _mongoUrl;
    private readonly string _serverDisplayName;

    public MongoDbService(IRepositoryConfigurationInternal configuration, IMongoDbFirewallStateService mongoDbFirewallStateService, IMongoDbClientProvider mongoDbClientProvider, IExecuteLimiter executeLimiter, ICollectionPool collectionPool, IInitiationLibrary initiationLibrary, ILogger logger)
    {
        _configuration = configuration;
        _mongoDbFirewallStateService = mongoDbFirewallStateService;
        ExecuteLimiter = executeLimiter;
        CollectionPool = collectionPool;
        InitiationLibrary = initiationLibrary;
        _logger = logger;
        _mongoUrl = configuration.GetDatabaseUrl() ?? throw new NullReferenceException("MongoUrl not found in configuration.");
        _serverDisplayName = ServerDisplayName.From(_mongoUrl.Url);
        _mongoClient = mongoDbClientProvider.GetClient(_mongoUrl);
        var settings = new MongoDatabaseSettings { WriteConcern = WriteConcern.WMajority };
        _mongoDatabase = _mongoClient.GetDatabase(_mongoUrl.DatabaseName, settings);
    }

    public event EventHandler<CollectionAccessEventArgs> CollectionAccessEvent;

    public IExecuteLimiter ExecuteLimiter { get; }
    public ICollectionPool CollectionPool { get; }
    public IInitiationLibrary InitiationLibrary { get; }

    public Task<IClientSessionHandle> StartSessionAsync(ClientSessionOptions options = null, CancellationToken cancellationToken = default)
    {
        return _mongoClient.StartSessionAsync(options, cancellationToken);
    }

    public async Task<IMongoCollection<T>> GetCollectionAsync<T>(string name)
    {
        await AssureFirewallAccessAsync();

        var collection = _mongoDatabase.GetCollection<T>(name);
        var databaseContext = _configuration.GetDatabaseContext();
        var fingerprint = new CollectionFingerprint
        {
            ConfigurationName = databaseContext.ConfigurationName?.Value ?? _configuration.GetConfigurationName(),
            DatabaseName = _mongoDatabase.DatabaseNamespace.DatabaseName,
            CollectionName = name
        };
        CollectionAccessEvent?.Invoke(this, new CollectionAccessEventArgs(fingerprint, _serverDisplayName, typeof(T), databaseContext.DatabasePart));

        return collection;
    }

    public async Task<IMongoCollection<BsonDocument>> GetCollectionAsync(string databaseName, string collectionName)
    {
        await AssureFirewallAccessAsync();

        var mongoDatabase = string.IsNullOrEmpty(databaseName) ? _mongoDatabase : _mongoClient.GetDatabase(databaseName);
        var collection = mongoDatabase.GetCollection<BsonDocument>(collectionName);
        var databaseContext = _configuration.GetDatabaseContext();
        var fingerprint = new CollectionFingerprint
        {
            ConfigurationName = databaseContext.ConfigurationName?.Value ?? _configuration.GetConfigurationName(),
            DatabaseName = mongoDatabase.DatabaseNamespace.DatabaseName,
            CollectionName = collectionName
        };
        CollectionAccessEvent?.Invoke(this, new CollectionAccessEventArgs(fingerprint, _serverDisplayName, typeof(BsonDocument), databaseContext.DatabasePart));

        return collection;
    }

    public async Task<IMongoCollection<T>> CreateCollectionAsync<T>(string name)
    {
        await _mongoDatabase.CreateCollectionAsync(name);
        return await GetCollectionAsync<T>(name);
    }

    public string GetConfigurationName()
    {
        return _configuration.GetDatabaseContext()?.ConfigurationName?.Value ?? _configuration.GetConfigurationName();
    }

    public async ValueTask<string> AssureFirewallAccessAsync(bool force = false)
    {
        if (_configuration.GetDatabaseUrl().Servers.All(x => x.Host.Contains("localhost", StringComparison.InvariantCultureIgnoreCase))) return null;
        var message = await _mongoDbFirewallStateService.AssureFirewallAccessAsync(_configuration.GetConfiguration().AccessInfo, force);
        _logger.LogDebug(message);
        return message;
    }

    public AssureIndexMode GetAssureIndexMode()
    {
        return _configuration?.GetAssureIndexMode() ?? AssureIndexMode.ByName;
    }

    public string GetDatabaseName()
    {
        return _mongoDatabase.DatabaseNamespace.DatabaseName;
    }

    public string GetDatabaseAddress()
    {
        return string.Join(",", _mongoClient.Settings.Servers.Select(x => $"{x.Host}:{x.Port}"));
    }

    public int GetMaxConnectionPoolSize()
    {
        return _mongoClient.Settings.MaxConnectionPoolSize;
    }

    public string GetServerKey()
    {
        return MongoDbClientProvider.GetServerKey(_mongoUrl);
    }

    public string GetDatabaseHostName()
    {
        return string.Join(",", _mongoClient.Settings.Servers.Select(x => x.Host));
    }

    public string ServerName => _serverDisplayName;

    public Task DropCollectionAsync(string name)
    {
        return _mongoDatabase.DropCollectionAsync(name);
    }

    public IEnumerable<string> GetCollections()
    {
        return _mongoDatabase.ListCollections().ToEnumerable().Select(x => x.AsBsonValue["name"].ToString());
    }

    public async IAsyncEnumerable<CollectionMeta> GetCollectionsWithMetaAsync(string databaseName = null, string collectionNameFilter = null, bool includeDetails = true)
    {
        var mongoDatabase = string.IsNullOrEmpty(databaseName) ? _mongoDatabase : _mongoClient.GetDatabase(databaseName);
        ListCollectionsOptions options = null;
        if (!string.IsNullOrEmpty(collectionNameFilter))
            options = new ListCollectionsOptions { Filter = Builders<BsonDocument>.Filter.Eq("name", collectionNameFilter) };
        IAsyncCursor<BsonDocument> collectionsCursor;
        try
        {
            collectionsCursor = await mongoDatabase.ListCollectionsAsync(options);
        }
        catch (MongoWaitQueueFullException e)
        {
            e.Data["Configuration"] = _configuration.GetConfigurationName();
            e.Data["Database"] = mongoDatabase.DatabaseNamespace.DatabaseName;
            throw;
        }
        var collections = collectionsCursor.ToEnumerable();

        var dbName = mongoDatabase.DatabaseNamespace.DatabaseName;

        foreach (var collection in collections)
        {
            var collectionName = collection["name"].AsString;

            if (!includeDetails)
            {
                yield return new CollectionMeta
                {
                    ConfigurationName = _configuration.GetConfigurationName(),
                    DatabaseName = dbName,
                    CollectionName = collectionName,
                    Server = _serverDisplayName,
                    DocumentCount = 0,
                    Size = 0,
                    Types = [],
                    Indexes = [],
                };
                continue;
            }

            var mongoCollection = mongoDatabase.GetCollection<BsonDocument>(collectionName);

            var typesTask = mongoCollection
                .Distinct<string>("_t", FilterDefinition<BsonDocument>.Empty)
                .ToListAsync();
            var statsTask = mongoDatabase.RunCommandAsync<SizeResult>(BuildCollStatsCommand(collectionName));
            var indexTask = BuildIndicesModel(mongoCollection);

            await Task.WhenAll(typesTask, statsTask, indexTask);

            yield return new CollectionMeta
            {
                ConfigurationName = _configuration.GetConfigurationName(),
                DatabaseName = dbName,
                CollectionName = collectionName,
                Server = _serverDisplayName,
                DocumentCount = statsTask.Result.Count,
                Size = statsTask.Result.Size,
                Types = typesTask.Result.ToArray(),
                Indexes = indexTask.Result
                    .Where(x => !x.Name.StartsWith("_id_"))
                    .ToArray(),
            };
        }
    }

    internal static async Task<List<IndexMeta>> BuildIndicesModel<T>(IMongoCollection<T> collection)
    {
        var indexModels = new List<IndexMeta>();
        using var cursor = await collection.Indexes.ListAsync();
        var indexDocs = await cursor.ToListAsync();

        foreach (var indexDoc in indexDocs)
        {
            var indexName = indexDoc.GetValue("name", BsonNull.Value).AsString;
            var isUnique = indexDoc.TryGetValue("unique", out var uniqueVal) && uniqueVal.AsBoolean;
            var keyDoc = indexDoc["key"].AsBsonDocument;

            var fields = keyDoc.Elements.Select(e => $"{e.Name}_{e.Value}").ToArray();

            indexModels.Add(new IndexMeta
            {
                Name = indexName,
                Fields = fields,
                IsUnique = isUnique
            });
        }

        return indexModels;
    }

    public async Task<bool> DoesCollectionExist(string name)
    {
        var filter = new BsonDocument("name", name);
        var options = new ListCollectionNamesOptions { Filter = filter };
        var exists = await (await _mongoDatabase.ListCollectionNamesAsync(options)).AnyAsync();
        return exists;
    }

    public async Task<CleanInfo> ReadCleanInfoAsync(string databaseName, string collectionName)
    {
        var mongoDatabase = string.IsNullOrEmpty(databaseName) ? _mongoDatabase : _mongoClient.GetDatabase(databaseName);
        var cleanCollection = mongoDatabase.GetCollection<BsonDocument>("_clean");
        var filter = new BsonDocument("_id", collectionName);
        var doc = await cleanCollection.Find(filter).SingleOrDefaultAsync();
        if (doc == null) return null;

        return new CleanInfo
        {
            SchemaFingerprint = doc.GetValue("SchemaFingerprint", "").AsString,
            CleanedAt = doc.GetValue("CleanedAt", DateTime.MinValue).ToUniversalTime(),
            DocumentsCleaned = doc.GetValue("DocumentsCleaned", 0).AsInt32
        };
    }

    public async Task<Dictionary<string, CleanInfo>> ReadAllCleanInfoAsync(string databaseName)
    {
        var mongoDatabase = string.IsNullOrEmpty(databaseName) ? _mongoDatabase : _mongoClient.GetDatabase(databaseName);
        var cleanCollection = mongoDatabase.GetCollection<BsonDocument>("_clean");
        var docs = await cleanCollection.Find(FilterDefinition<BsonDocument>.Empty).ToListAsync();
        var result = new Dictionary<string, CleanInfo>();
        foreach (var doc in docs)
        {
            var id = doc.GetValue("_id").AsString;
            result[id] = new CleanInfo
            {
                SchemaFingerprint = doc.GetValue("SchemaFingerprint", "").AsString,
                CleanedAt = doc.GetValue("CleanedAt", DateTime.MinValue).ToUniversalTime(),
                DocumentsCleaned = doc.GetValue("DocumentsCleaned", 0).AsInt32
            };
        }
        return result;
    }

    public long GetSize(string collectionName, IMongoDatabase mongoDatabase = null)
    {
        var size = (mongoDatabase ?? _mongoDatabase).RunCommand<SizeResult>(BuildCollStatsCommand(collectionName)).Size;
        return size;
    }

    public async Task<DatabaseInfo> GetInfoAsync(bool assureFirewall = true, CancellationToken cancellationToken = default)
    {
        try
        {
            var firewallMessage = string.Empty;
            if (assureFirewall)
            {
                // The firewall services take no token: bound the wait, the call runs on and caches its result.
                firewallMessage = await AssureFirewallAccessAsync().AsTask().WaitAsync(cancellationToken);
            }

            using var cursor = await _mongoDatabase.ListCollectionNamesAsync(cancellationToken: cancellationToken);
            var collectionNames = await cursor.ToListAsync(cancellationToken);

            return new DatabaseInfo
            {
                CanConnect = true,
                Message = GetDatabaseDescription(),
                Firewall = firewallMessage,
                CollectionCount = collectionNames.Count
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new DatabaseInfo
            {
                Message = $"Cancelled before {GetDatabaseDescription()} answered."
            };
        }
        catch (Exception e)
        {
            return new DatabaseInfo
            {
                Message = e.Message
            };
        }
    }

    public int? GetFetchSize()
    {
        return _configuration.GetConfiguration().FetchSize;
    }

    public bool GetAutoClean()
    {
        return _configuration.GetConfiguration().AutoClean;
    }

    public bool GetCleanOnStartup()
    {
        return _configuration.GetConfiguration().CleanOnStartup;
    }

    public CreateStrategy CreateCollectionStrategy()
    {
        return _configuration.GetConfiguration().CreateCollectionStrategy;
    }

    private string GetDatabaseDescription()
    {
        return $"{_serverDisplayName}/{_mongoDatabase.DatabaseNamespace.DatabaseName}";
    }

    public void DropDatabase(string name)
    {
        if (GetDatabaseName() != name) throw new InvalidOperationException();
        _mongoClient.DropDatabase(name);
    }

    public IEnumerable<string> GetDatabases()
    {
        var dbs = _mongoClient.ListDatabases(CancellationToken.None).ToList();
        return dbs.Select(x => x.AsBsonValue["name"].ToString());
    }

    public IMongoDatabase BaseMongoDatabase => _mongoDatabase;

    //NOTE: The command name has to be camelCase 'collStats'. Azure Cosmos DB for MongoDB dispatches the name
    //case-insensitively but then requires the element spelled exactly, so a lowercase 'collstats' fails there even
    //though a real MongoDB server accepts it. Built as a document rather than an interpolated json string, since a
    //collection name may contain a quote.
    internal static BsonDocument BuildCollStatsCommand(string collectionName)
    {
        return new BsonDocument("collStats", collectionName);
    }

    [BsonIgnoreExtraElements]
    // ReSharper disable once ClassNeverInstantiated.Local
    private record SizeResult
    {
        // ReSharper disable once UnusedAutoPropertyAccessor.Local -- set by the BSON serializer
        [BsonElement("size")]
        public long Size { get; init; }

        // ReSharper disable once UnusedAutoPropertyAccessor.Local -- set by the BSON serializer
        [BsonElement("count")]
        public long Count { get; init; }
    }
}