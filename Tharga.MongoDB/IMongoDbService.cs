using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using System.Collections.Generic;
using System.Threading.Tasks;
using Tharga.MongoDB.Configuration;

namespace Tharga.MongoDB;

public interface IMongoDbService
{
    Task<IMongoCollection<T>> GetCollectionAsync<T>(string name);

    /// <summary>
    /// Start a client session on the underlying MongoDB cluster. Used as the foundation for
    /// <c>MongoDbServiceFactoryTransactionExtensions.WithTransactionAsync</c>.
    /// </summary>
    Task<IClientSessionHandle> StartSessionAsync(ClientSessionOptions options = null, System.Threading.CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the raw <see cref="IMongoCollection{BsonDocument}"/> for an arbitrary database name.
    /// Used by document-inspection paths that operate on per-tenant databases (DatabasePart) without
    /// rebuilding the whole <see cref="IMongoDbService"/> instance per database.
    /// </summary>
    Task<IMongoCollection<BsonDocument>> GetCollectionAsync(string databaseName, string collectionName);

    Task<IMongoCollection<T>> CreateCollectionAsync<T>(string name);
    string GetConfigurationName();
    string GetDatabaseName();
    string GetDatabaseAddress();
    string GetDatabaseHostName();
    int GetMaxConnectionPoolSize();
    string GetServerKey();
    Task DropCollectionAsync(string name);
    IEnumerable<string> GetCollections();
    IAsyncEnumerable<CollectionMeta> GetCollectionsWithMetaAsync(string databaseName = null, string collectionNameFilter = null, bool includeDetails = true);
    Task<bool> DoesCollectionExist(string name);
    Task<CleanInfo> ReadCleanInfoAsync(string databaseName, string collectionName);
    Task<Dictionary<string, CleanInfo>> ReadAllCleanInfoAsync(string databaseName);
    void DropDatabase(string name);
    IEnumerable<string> GetDatabases();
    long GetSize(string collectionName, IMongoDatabase mongoDatabase = null);
    /// <summary>
    /// Checks that the database can be reached and counts its collections. Never throws: a failure, or a
    /// <paramref name="cancellationToken"/> that fires before the server answers, comes back as
    /// <see cref="DatabaseInfo.CanConnect"/> false with the reason in <see cref="DatabaseInfo.Message"/>.
    /// The firewall step takes no token; a cancellation stops the wait for it, and the firewall call runs on
    /// and caches its result for the next caller.
    /// </summary>
    Task<DatabaseInfo> GetInfoAsync(bool assureFirewall = true, System.Threading.CancellationToken cancellationToken = default);
    int? GetFetchSize();
    bool GetAutoClean();
    bool GetCleanOnStartup();
    CreateStrategy CreateCollectionStrategy();
    ValueTask<string> AssureFirewallAccessAsync(bool force = false);
    AssureIndexMode GetAssureIndexMode();
}