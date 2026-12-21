using AwesomeAssertions;
using Tharga.MongoDB.Internals;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// The write side of GitHub issue #212: a dynamic collection whose database name MongoDB rejects is never
/// persisted to <c>_monitor</c>. Kept apart from <see cref="DatabaseMonitorInvalidContextTests"/>, whose
/// cleanup reaches a local server after every test: these need no server and run in CI.
/// </summary>
public class DatabaseMonitorShouldPersistOnAccessTests
{
    [Theory]
    [InlineData(Registration.Dynamic, null, "Document_tenant", true)]
    [InlineData(Registration.Dynamic, Registration.NotInCode, "Document_tenant", true)]
    [InlineData(Registration.Dynamic, Registration.Dynamic, "Document_tenant", false)]
    [InlineData(Registration.Static, null, "Document_tenant", false)]
    [InlineData(Registration.Dynamic, null, "Document_has space", false)]
    public void ShouldPersistOnAccess_PersistsNewDynamicCollectionsWithAValidDatabaseName(Registration registration, Registration? previous, string databaseName, bool expected)
    {
        //Arrange
        var item = new CollectionInfo
        {
            ConfigurationName = "Default",
            DatabaseName = databaseName,
            CollectionName = "Documents",
            DatabasePart = "part",
            Server = "localhost",
            Registration = registration,
            EntityTypes = ["Entity"],
            CollectionType = null,
        };

        //Act
        var result = DatabaseMonitor.ShouldPersistOnAccess(item, previous);

        //Assert
        result.Should().Be(expected);
    }
}
