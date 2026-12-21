using System.Collections.Concurrent;
using MongoDB.Driver;
using Tharga.MongoDB.Configuration;

namespace Tharga.MongoDB.Internals;

/// <summary>
/// Resolved configurations and database URLs, one instance per service provider. It was static, keyed without the
/// connection string, so two service providers in one process shared URLs (#211).
/// </summary>
internal sealed class RepositoryConfigurationCache
{
    public ConcurrentDictionary<string, MongoDbConfig> Configurations { get; } = new();
    public ConcurrentDictionary<string, MongoUrl> DatabaseUrls { get; } = new();
}
