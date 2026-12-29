using System;
using MongoDB.Driver;
using Tharga.MongoDB.Configuration;

namespace Tharga.MongoDB.Internals;

internal class RepositoryConfigurationInternal : IRepositoryConfigurationInternal
{
    private readonly IMongoUrlBuilderLoader _mongoUrlBuilderLoader;
    private readonly IRepositoryConfiguration _repositoryConfiguration;
    private readonly DatabaseOptions _databaseOptions;
    private readonly string _environmentName;
    private readonly Lazy<DatabaseContext> _databaseContext;
    private readonly RepositoryConfigurationCache _cache;

    public RepositoryConfigurationInternal(IMongoUrlBuilderLoader mongoUrlBuilderLoader, IRepositoryConfiguration repositoryConfiguration, DatabaseOptions databaseOptions, Func<DatabaseContext> databaseContextLoader, RepositoryConfigurationCache cache, string environmentName = null)
    {
        _mongoUrlBuilderLoader = mongoUrlBuilderLoader;
        _repositoryConfiguration = repositoryConfiguration;
        _databaseOptions = databaseOptions;
        _environmentName = environmentName;
        _databaseContext = new Lazy<DatabaseContext>(() => databaseContextLoader?.Invoke());
        _cache = cache;
    }

    public ConfigurationName GetConfigurationName()
    {
        var configurationName = _databaseContext.Value?.ConfigurationName?.Value ?? _databaseOptions.DefaultConfigurationName ?? throw new NullReferenceException("No default configuration name provided.");
        return configurationName;
    }

    public DatabaseContext GetDatabaseContext()
    {
        return _databaseContext.Value;
    }

    public MongoUrl GetDatabaseUrl()
    {
        var databaseName = (_databaseContext.Value as DatabaseContextWithFingerprint)?.DatabaseName;
        if (databaseName != null)
        {
            var result = _mongoUrlBuilderLoader.GetConnectionStringBuilder(_databaseContext.Value);

            var mongoUrl = result.Builder.Build(result.ConnectionStringLoader(), null);

            //NOTE: MongoUrl.Url, not ToString(), which masks the credentials from driver 3.14.1 (#249). The builder
            //      sets the name, so options after it (?authSource=...) stay in place.
            mongoUrl = new global::MongoDB.Driver.MongoUrlBuilder(mongoUrl.Url) { DatabaseName = databaseName }.ToMongoUrl();
            return result.ApplyPoolSizeOverride(mongoUrl);
        }
        else
        {
            var configurationName = GetConfigurationName();
            var key = $"{_environmentName}.{configurationName}.{_databaseContext.Value?.CollectionName}.{_databaseContext.Value?.DatabasePart}";
            if (_cache.TryGetDatabaseUrl(key, out var mongoUrl)) return mongoUrl;

            var result = _mongoUrlBuilderLoader.GetConnectionStringBuilder(_databaseContext.Value);

            mongoUrl = result.Builder.Build(result.ConnectionStringLoader(), _databaseContext.Value?.DatabasePart);
            mongoUrl = result.ApplyPoolSizeOverride(mongoUrl);

            _cache.AddDatabaseUrl(key, mongoUrl);
            return mongoUrl;
        }
    }

    public MongoDbConfig GetConfiguration()
    {
        var configurationName = GetConfigurationName();
        var key = $"{configurationName}.{_databaseContext.Value?.CollectionName}";
        if (_cache.TryGetConfiguration(key, out var configuration)) return configuration;

        configuration = _repositoryConfiguration.GetConfiguration(configurationName);
        _cache.AddConfiguration(key, configuration);
        return configuration;
    }

    public AssureIndexMode GetAssureIndexMode() => _databaseOptions?.AssureIndex ?? AssureIndexMode.ByName;
}