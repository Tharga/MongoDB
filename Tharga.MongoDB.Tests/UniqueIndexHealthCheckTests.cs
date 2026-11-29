using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Tharga.MongoDB.Configuration;
using Tharga.MongoDB.Disk;
using Tharga.MongoDB.HealthChecks;
using Tharga.MongoDB.Internals;
using Tharga.MongoDB.Tests.Support;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// Coverage for GitHub issue #207: a unique index that failed to create is recorded as unique and reported by
/// the opt-in unique-index health check.
/// </summary>
[Collection("Sequential")]
public class UniqueIndexHealthCheckTests
{
    private const string Server = "test-server";
    private const string Database = "test-db";
    private const string Collection = "test-collection";

    [Fact]
    public async Task NoFailures_IsHealthy()
    {
        var library = CreateInitiated();

        var result = await new MongoDbUniqueIndexHealthCheck(library).CheckHealthAsync(Context());

        result.Status.Should().Be(HealthStatus.Healthy);
    }

    [Fact]
    public async Task FailedIndexThatIsNotUnique_IsHealthy()
    {
        var library = CreateInitiated();
        library.AddFailedInitiateIndex(Server, Database, Collection, IndexFailOperation.Create, "ix_plain", "boom");

        var result = await new MongoDbUniqueIndexHealthCheck(library).CheckHealthAsync(Context());

        result.Status.Should().Be(HealthStatus.Healthy);
    }

    [Fact]
    public async Task FailedDropOfUniqueIndex_IsHealthy()
    {
        var library = CreateInitiated();
        library.AddFailedInitiateIndex(Server, Database, Collection, IndexFailOperation.Drop, "ix_unique", "boom", isUnique: true);

        var result = await new MongoDbUniqueIndexHealthCheck(library).CheckHealthAsync(Context());

        result.Status.Should().Be(HealthStatus.Healthy);
    }

    [Fact]
    public async Task FailedUniqueIndex_ReportsTheRegistrationFailureStatus_AndNamesIt()
    {
        var library = CreateInitiated();
        library.AddFailedInitiateIndex(Server, Database, Collection, IndexFailOperation.Create, "ix_unique", "E11000 duplicate key", isUnique: true);

        var result = await new MongoDbUniqueIndexHealthCheck(library).CheckHealthAsync(Context(HealthStatus.Degraded));

        result.Status.Should().Be(HealthStatus.Degraded);
        result.Description.Should().Contain("ix_unique");
        result.Data.Should().ContainKey($"{Server}.{Database}.{Collection}").WhoseValue.Should().Be("ix_unique");
    }

    [Fact]
    public void Registration_DefaultsToDegraded()
    {
        var services = new ServiceCollection();
        services.AddHealthChecks().AddMongoDbUniqueIndexes();

        var registration = services.BuildServiceProvider().GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations.Single();

        registration.Name.Should().Be("mongodb-unique-indexes");
        registration.FailureStatus.Should().Be(HealthStatus.Degraded);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task UniqueIndexBlockedByDuplicates_IsRecordedAsUnique_AndReported()
    {
        var databaseName = $"Tharga_MongoDb_Test_{Guid.NewGuid()}";
        var library = new InitiationLibrary();
        var factory = TestMongoDbServiceFactory.Build(databaseName, library);
        try
        {
            var raw = new MongoClient("mongodb://localhost:27017").GetDatabase(databaseName).GetCollection<TestEntity>(DuplicatesCollection.Name);
            await raw.InsertManyAsync([
                new TestEntity { Id = ObjectId.GenerateNewId(), Value = "dup" },
                new TestEntity { Id = ObjectId.GenerateNewId(), Value = "dup" }
            ]);

            var sut = new DuplicatesCollection(factory);
            await sut.CountAsync(x => true);

            sut.GetFailedIndices().Should().ContainSingle().Which.IsUnique.Should().BeTrue();
            var result = await new MongoDbUniqueIndexHealthCheck(library).CheckHealthAsync(Context(HealthStatus.Degraded));
            result.Status.Should().Be(HealthStatus.Degraded);
            result.Description.Should().Contain(DuplicatesCollection.UniqueIndexName);
        }
        finally
        {
            factory.GetMongoDbService(() => null).DropDatabase(databaseName);
        }
    }

    private static InitiationLibrary CreateInitiated()
    {
        var library = new InitiationLibrary();
        library.ShouldInitiate(Server, Database, Collection).Should().BeTrue();
        return library;
    }

    private static HealthCheckContext Context(HealthStatus failureStatus = HealthStatus.Unhealthy)
        => new() { Registration = new HealthCheckRegistration("mongodb-unique-indexes", Mock.Of<IHealthCheck>(), failureStatus, tags: null) };

    private class DuplicatesCollection : DiskRepositoryCollectionBase<TestEntity, ObjectId>
    {
        public const string Name = "Duplicates";
        public const string UniqueIndexName = "UniqueValue";

        public DuplicatesCollection(IMongoDbServiceFactory mongoDbServiceFactory)
            : base(mongoDbServiceFactory, null, null)
        {
        }

        public override string CollectionName => Name;
        public override CreateStrategy CreateCollectionStrategy => CreateStrategy.CreateOnAdd;

        public override IEnumerable<CreateIndexModel<TestEntity>> Indices =>
        [
            new(Builders<TestEntity>.IndexKeys.Ascending(x => x.Value), new CreateIndexOptions { Unique = true, Name = UniqueIndexName })
        ];
    }
}
