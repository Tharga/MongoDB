using Microsoft.Extensions.Diagnostics.HealthChecks;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tharga.MongoDB.Internals;

namespace Tharga.MongoDB.HealthChecks;

/// <summary>
/// An <see cref="IHealthCheck"/> that reports declared unique indexes that failed to create in this process.
/// Such a collection has no uniqueness constraint, so duplicates can be written until the index is created
/// (typically after the duplicates already in it are removed). Register via
/// <c>services.AddHealthChecks().AddMongoDbUniqueIndexes()</c>. Failures are tracked per process, so each
/// instance of a scaled-out host reports what it has seen itself.
/// </summary>
public sealed class MongoDbUniqueIndexHealthCheck : IHealthCheck
{
    private readonly IInitiationLibrary _initiationLibrary;

    public MongoDbUniqueIndexHealthCheck(IInitiationLibrary initiationLibrary)
    {
        _initiationLibrary = initiationLibrary;
    }

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var failed = _initiationLibrary.GetCollectionsWithFailures()
            .Select(c => (Key: $"{c.ServerName}.{c.DatabaseName}.{c.CollectionName}",
                Indexes: _initiationLibrary.GetFailedIndices(c.ServerName, c.DatabaseName, c.CollectionName)
                    .Where(f => f.IsUnique && f.Operation == IndexFailOperation.Create)
                    .Select(f => f.Name)
                    .ToArray()))
            .Where(c => c.Indexes.Length > 0)
            .ToArray();

        if (failed.Length == 0)
            return Task.FromResult(HealthCheckResult.Healthy("No unique index has failed to create."));

        var data = failed.ToDictionary(c => c.Key, c => (object)string.Join(", ", c.Indexes));
        var description = $"{failed.Sum(c => c.Indexes.Length)} unique index(es) failed to create: " +
            string.Join("; ", failed.Select(c => $"{c.Key}: {string.Join(", ", c.Indexes)}"));

        return Task.FromResult(new HealthCheckResult(context.Registration.FailureStatus, description, exception: null, data: data));
    }
}
