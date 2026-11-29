using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Tharga.MongoDB.Internals;

internal static class StartupIndexAssurance
{
    /// <summary>
    /// Creates every registered static collection that declares a unique index and does not exist yet, with its
    /// declared indexes. The monitor-based startup pass only sees collections that exist, so on a fresh database
    /// these would otherwise get their unique index from the first write. Returns how many were created.
    /// </summary>
    public static async Task<int> AssureMissingUniqueIndexesAsync(IServiceProvider serviceProvider, IMongoDbInstance mongoDbInstance, ILogger logger)
    {
        var created = 0;
        foreach (var (serviceType, implementationType) in mongoDbInstance.RegisteredCollections.ToArray())
        {
            if (IsDynamic(implementationType)) continue;

            try
            {
                using var scope = serviceProvider.CreateScope();
                if (scope.ServiceProvider.GetService(serviceType) is not RepositoryCollectionBase collection) continue;

                if (!await collection.AssureMissingUniqueIndexAsync()) continue;

                created++;
                logger?.LogInformation("Created collection {CollectionName} with its unique index at startup.", collection.CollectionName);
            }
            catch (Exception e)
            {
                logger?.LogError(e, "Failed to create {ServiceType} with its unique index at startup.", serviceType.Name);
            }
        }

        return created;
    }

    private static bool IsDynamic(Type implementationType)
    {
        return implementationType
            .GetConstructors()
            .Any(ctor => ctor.GetParameters().Any(param => param.ParameterType == typeof(DatabaseContext)));
    }
}
