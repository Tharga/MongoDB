using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Tharga.MongoDB.Configuration;
using Tharga.MongoDB.Internals;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// #239: every name under <c>ConnectionStrings</c> was taken as a MongoDB configuration, so a host that also keeps a
/// SQL Server or Redis connection string there failed its startup check, lost the monitor's Collections tab, and had
/// that string (password included) logged. Only a value that is a MongoDB URL makes a configuration. The default
/// configuration and an empty value (a placeholder filled in elsewhere) are kept as before.
/// </summary>
public class ConnectionStringConfigurationNameTests
{
    private const string MongoDb = "mongodb://localhost:27017/Db";
    private const string SqlServer = "Server=localhost;Database=Other;User Id=sa;Password=Secret1;";
    private const string Redis = "localhost:6379,password=Secret2";

    private static string[] Names(Dictionary<string, string> connectionStrings, DatabaseOptions options = null)
    {
        var values = connectionStrings.ToDictionary(x => $"ConnectionStrings:{x.Key}", x => x.Value);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var provider = new ServiceCollection().AddSingleton<IConfiguration>(configuration).BuildServiceProvider();
        return new RepositoryConfiguration(provider, options ?? new DatabaseOptions()).GetDatabaseConfigurationNames().ToArray();
    }

    [Fact]
    public void ConnectionStringsThatAreNotMongoDb_AreNotConfigurations()
    {
        //Arrange
        var connectionStrings = new Dictionary<string, string>
        {
            ["Default"] = MongoDb,
            ["Sql"] = SqlServer,
            ["Redis"] = Redis,
        };

        //Act
        var names = Names(connectionStrings);

        //Assert
        names.Should().BeEquivalentTo(["Default"]);
    }

    [Theory]
    [InlineData("mongodb://localhost:27017/Db")]
    [InlineData("mongodb+srv://user:password@cluster.example.net/Db")]
    [InlineData("MongoDB://localhost:27017/Db")]
    [InlineData("  mongodb://localhost:27017/Db  ")]
    [InlineData("")]
    public void MongoDbAndEmptyConnectionStrings_AreConfigurations(string value)
    {
        //Arrange
        var connectionStrings = new Dictionary<string, string>
        {
            ["Default"] = MongoDb,
            ["Other"] = value,
        };

        //Act
        var names = Names(connectionStrings);

        //Assert
        names.Should().BeEquivalentTo(["Default", "Other"], "a MongoDB string, even a mistyped one, must still be checked at startup, and an empty one is a placeholder");
    }

    [Fact]
    public void TheDefaultConfiguration_IsKept_WhateverItsValue()
    {
        //Arrange
        var connectionStrings = new Dictionary<string, string> { ["Default"] = SqlServer };

        //Act
        var names = Names(connectionStrings);

        //Assert
        names.Should().BeEquivalentTo(["Default"], "a string under the default name is meant for MongoDB, and a wrong one must still stop the startup");
    }

    /// <summary>With a <c>ReadyCallback</c> the default name is not added on its own; it comes from the section.</summary>
    [Fact]
    public void TheDefaultConfiguration_IsKept_WhateverItsValue_WhenTheConnectionStringsArriveLater()
    {
        //Arrange
        var connectionStrings = new Dictionary<string, string> { ["Default"] = SqlServer, ["Sql"] = SqlServer };
        var options = new DatabaseOptions { ReadyCallback = (_, _) => { } };

        //Act
        var names = Names(connectionStrings, options);

        //Assert
        names.Should().BeEquivalentTo(["Default"]);
    }
}
