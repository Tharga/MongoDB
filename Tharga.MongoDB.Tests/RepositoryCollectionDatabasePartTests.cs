using AwesomeAssertions;
using MongoDB.Bson;
using Moq;
using Tharga.MongoDB.Lockable;
using Tharga.MongoDB.Tests.Support;
using Xunit;

namespace Tharga.MongoDB.Tests;

public class RepositoryCollectionDatabasePartTests
{
    [Theory]
    [InlineData("Orders", "TenantA")]
    [InlineData(null, "TenantA")]
    [InlineData("Orders", null)]
    public void DatabasePart_ReturnsTheContextPartIndependentlyOfTheCollectionName(string collectionName, string databasePart)
    {
        var context = new DatabaseContext { CollectionName = collectionName, DatabasePart = databasePart };
        var collection = new TestCollection(context);

        collection.DatabasePart.Should().Be(databasePart);
    }

    [Fact]
    public void DatabasePart_WithoutContext_ReturnsNull()
    {
        var collection = new TestCollection(null);

        collection.DatabasePart.Should().BeNull();
    }

    [Fact]
    public void DatabasePart_CanStillBeOverridden()
    {
        TestCollection collection = new CustomCollection(new DatabaseContext { DatabasePart = "TenantA" });

        collection.DatabasePart.Should().Be("Custom");
    }

    private class TestCollection(DatabaseContext context)
        : LockableRepositoryCollectionBase<LockableTestEntity, ObjectId>(Mock.Of<IMongoDbServiceFactory>(), databaseContext: context)
    {
    }

    private sealed class CustomCollection(DatabaseContext context) : TestCollection(context)
    {
        public override string DatabasePart => "Custom";
    }
}
