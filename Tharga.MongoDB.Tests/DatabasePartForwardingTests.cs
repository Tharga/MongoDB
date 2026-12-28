using System;
using System.Collections.Generic;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Tharga.MongoDB.Atlas;
using Tharga.MongoDB.Configuration;
using Tharga.MongoDB.Disk;
using Tharga.MongoDB.Internals;
using Tharga.MongoDB.Tests.Support;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// #229, beyond <see cref="RepositoryCollectionDatabasePartTests"/>: the collection <see cref="ICollectionProvider"/>
/// returns and the disk collection inside a lockable one forward <c>DatabasePart</c>, and an override without a context
/// still decides the database. No server is contacted.
/// </summary>
public class DatabasePartForwardingTests
{
    [Fact]
    public void ProviderCollection_WithContext_ReturnsTheContextsPart()
    {
        //Arrange
        var context = new DatabaseContext { CollectionName = "C", DatabasePart = "c" };

        //Act
        var sut = new GenericDiskRepositoryCollection<TestEntity, ObjectId>(CreateFactory(out _), context, NullLogger.Instance, null);

        //Assert
        sut.DatabasePart.Should().Be("c");
    }

    [Fact]
    public void ProxiedCollection_ReturnsTheProxysPart()
    {
        //Arrange: the disk collection inside a lockable one gets the lockable as proxy, with the same context.
        var factory = CreateFactory(out _);
        var context = new DatabaseContext { CollectionName = "C", DatabasePart = "c" };
        var proxy = new PartCollection(factory, context);

        //Act
        var sut = new GenericDiskRepositoryCollection<TestEntity, ObjectId>(factory, context, NullLogger.Instance, proxy);

        //Assert
        sut.DatabasePart.Should().Be("c");
    }

    [Fact]
    public void OverrideWithoutContext_DecidesThePartTheServiceIsAskedFor()
    {
        //Act
        var sut = new OverriddenPartCollection(CreateFactory(out var loaders));

        //Assert
        sut.DatabasePart.Should().Be(OverriddenPartCollection.Part);
        loaders.Should().ContainSingle();
        loaders[0]().DatabasePart.Should().Be(OverriddenPartCollection.Part);
    }

    private static IMongoDbServiceFactory CreateFactory(out List<Func<DatabaseContext>> loaders)
    {
        var configuration = new Mock<IRepositoryConfigurationInternal>();
        configuration.Setup(x => x.GetDatabaseUrl()).Returns(new MongoUrl("mongodb://localhost:27017/Tharga_MongoDb_DatabasePart"));
        var clientProvider = new Mock<IMongoDbClientProvider>();
        clientProvider.Setup(x => x.GetClient(It.IsAny<MongoUrl>())).Returns((MongoUrl url) => new MongoClient(MongoClientSettings.FromUrl(url)));
        var service = new MongoDbService(configuration.Object, Mock.Of<IMongoDbFirewallStateService>(), clientProvider.Object, Mock.Of<IExecuteLimiter>(), Mock.Of<ICollectionPool>(), Mock.Of<IInitiationLibrary>(), NullLogger.Instance);

        var captured = new List<Func<DatabaseContext>>();
        var factory = new Mock<IMongoDbServiceFactory>();
        factory.Setup(x => x.GetMongoDbService(It.IsAny<Func<DatabaseContext>>()))
            .Callback<Func<DatabaseContext>>(loader => captured.Add(loader))
            .Returns(service);
        loaders = captured;
        return factory.Object;
    }

    private sealed class PartCollection : DiskRepositoryCollectionBase<TestEntity, ObjectId>
    {
        public PartCollection(IMongoDbServiceFactory factory, DatabaseContext context)
            : base(factory, NullLogger.Instance, context)
        {
        }
    }

    private sealed class OverriddenPartCollection : DiskRepositoryCollectionBase<TestEntity, ObjectId>
    {
        public const string Part = "override";

        public OverriddenPartCollection(IMongoDbServiceFactory factory)
            : base(factory)
        {
        }

        public override string DatabasePart => Part;
    }
}
