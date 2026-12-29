using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Tharga.MongoDB.Configuration;

namespace Tharga.MongoDB.Internals;

internal class RepositoryConfiguration : IRepositoryConfiguration
{
    //NOTE: Static, since this type is registered transient: each name left out is logged once per process.
    private static readonly ConcurrentDictionary<string, byte> LoggedNonMongoDbNames = new(StringComparer.OrdinalIgnoreCase);

    private readonly IServiceProvider _serviceProvider;
    private readonly IConfiguration _configuration;
    private readonly DatabaseOptions _databaseOptions;
    private readonly ILogger<RepositoryConfiguration> _logger;

    internal RepositoryConfiguration(IServiceProvider serviceProvider, DatabaseOptions databaseOptions)
    {
        _serviceProvider = serviceProvider;
        _configuration = serviceProvider.GetService<IConfiguration>();
        _databaseOptions = databaseOptions;
        _logger = serviceProvider.GetService<ILogger<RepositoryConfiguration>>();
    }

    public string GetRawDatabaseUrl(string configurationName = null)
    {
        var name = configurationName ?? _databaseOptions.DefaultConfigurationName ?? throw new NullReferenceException("No default configuration name provided.");

        return _databaseOptions.ConnectionStringLoader?.Invoke(name, _serviceProvider).GetAwaiter().GetResult() ?? _configuration?.GetConnectionString(name);
    }

    public MongoDbConfig GetConfiguration(string configurationName = null)
    {
        var name = configurationName ?? _databaseOptions.DefaultConfigurationName ?? throw new NullReferenceException("No default configuration name provided.");

        //Provided as named parameter
        MongoDbConfiguration c1 = null;
        var configurationTree = _databaseOptions.ConfigurationLoader?.Invoke(_serviceProvider)?.GetAwaiter().GetResult();
        configurationTree?.Configurations?.TryGetValue(name, out c1);

        //Provided as general parameter
        var c2 = configurationTree as MongoDbConfiguration;

        //Configured as named parameter
        var c3 = new Lazy<MongoDbConfiguration>(() => GetConfigValue<MongoDbConfiguration>($"MongoDB:{name}"));

        //Configured as general parameter
        var c4 = new Lazy<MongoDbConfiguration>(() => GetConfigValue<MongoDbConfiguration>("MongoDB"));

        var configuration = new MongoDbConfig
        {
            AccessInfo = c1?.AccessInfo ?? c2?.AccessInfo ?? c3.Value?.AccessInfo ?? c4.Value?.AccessInfo,
            FetchSize = c1?.FetchSize ?? c2?.FetchSize ?? c3.Value?.FetchSize ?? c4.Value?.FetchSize,
            AutoClean = c1?.AutoClean ?? c2?.AutoClean ?? c3.Value?.AutoClean ?? c4.Value?.AutoClean ?? true,
            CleanOnStartup = c1?.CleanOnStartup ?? c2?.CleanOnStartup ?? c3.Value?.CleanOnStartup ?? c4.Value?.CleanOnStartup ?? false,
            // ReSharper disable once ConstantNullCoalescingCondition -- a false positive: a loaded tree can carry its own value (CreateCollectionStrategyConfigurationTests)
            CreateCollectionStrategy = c1?.CreateCollectionStrategy ?? c2?.CreateCollectionStrategy ?? c3.Value?.CreateCollectionStrategy ?? c4.Value?.CreateCollectionStrategy ?? CreateStrategy.CreateOnAdd,
        };

        return configuration;
    }

    public IEnumerable<string> GetDatabaseConfigurationNames()
    {
        foreach (var p in GetAllConfigurationNames().Distinct())
        {
            yield return p;
        }
    }

    private IEnumerable<string> GetAllConfigurationNames()
    {
        var any = false;
        var connectionStrings = _configuration?.GetSection("ConnectionStrings");
        if (connectionStrings != null)
        {
            foreach (var connectionString in connectionStrings.GetChildren())
            {
                if (!IsMongoDbConfiguration(connectionString.Key, connectionString.Value)) continue;

                any = true;
                yield return connectionString.Key;
            }
        }

        var configurationTree = _databaseOptions.ConfigurationLoader?.Invoke(_serviceProvider)?.GetAwaiter().GetResult();
        if (configurationTree?.Configurations != null)
        {
            foreach (var key in configurationTree.Configurations.Keys)
            {
                any = true;
                yield return key;
            }
        }

        if (!any || !string.IsNullOrEmpty(_databaseOptions.DefaultConfigurationName))
        {
            if (_databaseOptions.ReadyCallback == null) //NOTE: Only return "Default" if connection string are not provided by service.
            {
                yield return _databaseOptions.DefaultConfigurationName ?? throw new NullReferenceException("No default configuration name provided.");
            }
        }
    }

    //NOTE: Other connection strings (SQL Server, Redis) often share the ConnectionStrings section. Only a MongoDB URL
    //      makes a configuration (#239); case and leading spaces are ignored, so a mistyped one is still checked at
    //      startup. An empty value is a placeholder filled in elsewhere, and a string under the default name is meant
    //      for MongoDB whatever it holds. Only the name is logged, never the value.
    private bool IsMongoDbConfiguration(string name, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;
        if (string.Equals(name, _databaseOptions.DefaultConfigurationName, StringComparison.OrdinalIgnoreCase)) return true;

        var url = value.TrimStart();
        if (url.StartsWith("mongodb://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("mongodb+srv://", StringComparison.OrdinalIgnoreCase)) return true;

        if (LoggedNonMongoDbNames.TryAdd(name, 0))
        {
            _logger?.LogDebug("Connection string {ConfigurationName} is not a MongoDB connection string, so it is not used as a MongoDB configuration.", name);
        }

        return false;
    }

    private T GetConfigValue<T>(string path) where T : new()
    {
        var obj = new T();
        _configuration?.GetSection(path).Bind(obj);
        return obj;
    }
}
