using System;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using Moq;
using Moq.AutoMock;
using Tharga.MongoDB.Configuration;
using Tharga.MongoDB.Internals;

namespace Tharga.MongoDB.Tests.Support;

/// <summary>
/// Builds a service factory on the local MongoDB with a real collection pool and the given initiation library.
/// Two factories built with separate libraries on one database behave like two processes.
/// </summary>
internal static class TestMongoDbServiceFactory
{
    public static IMongoDbServiceFactory Build(string databaseName, IInitiationLibrary initiationLibrary)
    {
        var mocker = new AutoMocker(MockBehavior.Strict);

        var configurationMock = new Mock<IRepositoryConfigurationInternal>(MockBehavior.Strict);
        configurationMock.Setup(x => x.GetDatabaseUrl()).Returns(() => new MongoUrl($"mongodb://localhost:27017/{databaseName}"));
        configurationMock.Setup(x => x.GetConfiguration()).Returns(Mock.Of<MongoDbConfig>(x => x.FetchSize == 100));
        configurationMock.Setup(x => x.GetAssureIndexMode()).Returns(AssureIndexMode.ByName);
        configurationMock.Setup(x => x.GetConfigurationName()).Returns("Default");
        configurationMock.Setup(x => x.GetDatabaseContext()).Returns(Mock.Of<DatabaseContext>());

        var configurationLoaderMock = new Mock<IRepositoryConfigurationLoader>(MockBehavior.Strict);
        configurationLoaderMock.Setup(x => x.GetConfiguration(It.IsAny<Func<DatabaseContext>>())).Returns(configurationMock.Object);
        mocker.Use(configurationLoaderMock);

        var mongoDbClientProvider = new Mock<IMongoDbClientProvider>(MockBehavior.Strict);
        mongoDbClientProvider.Setup(x => x.GetClient(It.IsAny<MongoUrl>())).Returns((MongoUrl mongoUrl) => new MongoClient(MongoClientSettings.FromUrl(mongoUrl)));
        mocker.Use(mongoDbClientProvider);

        mocker.Use((IExecuteLimiter)new ExecuteLimiter(Mock.Of<IOptions<ExecuteLimiterOptions>>(x => x.Value == new ExecuteLimiterOptions()), null));
        mocker.Use<ICollectionPool>(new CollectionPool());
        mocker.Use(initiationLibrary);

        return mocker.CreateInstance<MongoDbServiceFactory>();
    }
}
