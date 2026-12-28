using System;
using AwesomeAssertions;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
using Moq;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// #239: the driver's parse error echoes the connection string. For a SQL Server or Redis string it is echoed in full,
/// password included, and for some MongoDB strings too (<c>mongodb://user:secret</c> without a host); the built-in URL
/// builder's own error for an unresolved variable echoed it as well. That message went into the startup check, the
/// health check, the startup failure and the logs. The builder's errors never carry the string.
/// </summary>
public class MongoUrlBuilderMessageTests
{
    private const string Secret = "Secret1";

    private static Internals.MongoUrlBuilder Sut() => new(Mock.Of<IHostEnvironment>(x => x.EnvironmentName == "Production"));

    [Theory]
    [InlineData("Server=localhost;Database=Other;User Id=sa;Password=" + Secret + ";")]
    [InlineData("localhost:6379,password=" + Secret)]
    public void NotAMongoDbConnectionString_ThrowsWithoutTheString(string connectionString)
    {
        //Arrange
        var sut = Sut();

        //Act
        var act = () => sut.Build(connectionString, null);

        //Assert
        var exception = act.Should().Throw<MongoConfigurationException>().Which;
        exception.ToString().Should().NotContain(Secret);
        exception.Message.Should().Contain("mongodb://", "the message says what a MongoDB connection string looks like");
    }

    [Fact]
    public void AnInvalidMongoDbConnectionString_ThrowsWithoutTheString()
    {
        //Arrange
        var sut = Sut();

        //Act
        var act = () => sut.Build($"mongodb://user:{Secret}", null);

        //Assert
        act.Should().Throw<MongoConfigurationException>().Which.ToString().Should().NotContain(Secret);
    }

    [Fact]
    public void AnUnresolvedVariable_IsNamed_WithoutTheString()
    {
        //Arrange
        var sut = Sut();

        //Act
        var act = () => sut.Build($"mongodb://user:{Secret}@localhost:27017/Db{{tenant}}", null);

        //Assert
        var exception = act.Should().Throw<InvalidOperationException>().Which;
        exception.ToString().Should().NotContain(Secret);
        exception.Message.Should().Contain("{tenant}");
    }

    /// <summary>Pin: a valid string still builds.</summary>
    [Fact]
    public void AValidMongoDbConnectionString_Builds()
    {
        //Arrange
        var sut = Sut();

        //Act
        var result = sut.Build("mongodb://localhost:27017/Db{part}", "Tenant");

        //Assert
        result.DatabaseName.Should().Be("Db_Tenant");
    }
}
