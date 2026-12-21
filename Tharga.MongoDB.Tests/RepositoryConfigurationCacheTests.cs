using System;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
using Moq;
using Tharga.MongoDB.Configuration;
using Tharga.MongoDB.Internals;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// Coverage for GitHub issue #211. The resolved database URL was cached in a static dictionary keyed without the
/// connection string, so a second service provider in the process got the first one's URL.
/// </summary>
public class RepositoryConfigurationCacheTests
{
    private const string CollectionName = "Orders";

    private readonly string _configurationName = $"Issue211_{Guid.NewGuid():N}";

    [Fact]
    public void TwoServiceProviders_WithTheSameConfigurationName_ResolveTheirOwnDatabaseUrls()
    {
        //Arrange
        var unreachable = BuildProvider("mongodb://127.0.0.1:1/A?serverSelectionTimeoutMS=100", out _);
        var reachable = BuildProvider("mongodb://localhost:27017/B", out _);

        //Act
        var first = ResolveUrl(unreachable);
        var second = ResolveUrl(reachable);

        //Assert
        first.DatabaseName.Should().Be("A");
        second.DatabaseName.Should().Be("B");
        second.Server.Port.Should().Be(27017);
    }

    [Fact]
    public void OneServiceProvider_ResolvingTheSameContextTwice_ReadsTheConnectionStringOnce()
    {
        //Arrange
        var provider = BuildProvider("mongodb://localhost:27017/B", out var loads);

        //Act
        ResolveUrl(provider);
        ResolveUrl(provider);

        //Assert
        loads().Should().Be(1, "the cache still serves repeat lookups within one service provider");
    }

    private MongoUrl ResolveUrl(IServiceProvider provider)
    {
        return provider.GetRequiredService<IRepositoryConfigurationLoader>()
            .GetConfiguration(() => new DatabaseContext { ConfigurationName = _configurationName, CollectionName = CollectionName })
            .GetDatabaseUrl();
    }

    private ServiceProvider BuildProvider(string connectionString, out Func<int> loads)
    {
        var count = 0;
        loads = () => count;

        var services = new ServiceCollection().AddLogging();
        var hostEnvironment = new Mock<IHostEnvironment>();
        hostEnvironment.SetupGet(x => x.EnvironmentName).Returns("Production");
        services.AddSingleton(hostEnvironment.Object);

        services.AddMongoDB(new ConfigurationBuilder().Build(), o =>
        {
            o.AutoRegisterRepositories = false;
            o.AutoRegisterCollections = false;
            o.DefaultConfigurationName = _configurationName;
            o.ConnectionStringLoader = (_, _) =>
            {
                count++;
                return Task.FromResult<ConnectionString>(connectionString);
            };
        });

        return services.BuildServiceProvider();
    }
}
