using System;
using AwesomeAssertions;
using Tharga.MongoDB.Internals;
using Xunit;

namespace Tharga.MongoDB.Tests;

public class DatabaseNameRulesTests
{
    [Theory]
    [InlineData("Document")]
    [InlineData("Document_tenant-2")]
    [InlineData("Tharga_MongoDb_Test")]
    public void IsValid_AcceptsOrdinaryNames(string databaseName)
    {
        DatabaseNameRules.IsValid(databaseName).Should().BeTrue();
    }

    [Theory]
    [InlineData("Document_has space")]
    [InlineData("Document.part")]
    [InlineData("Document/part")]
    [InlineData("Document\\part")]
    [InlineData("Document\"part")]
    [InlineData("Document$part")]
    [InlineData("Document\0part")]
    [InlineData("")]
    [InlineData(null)]
    public void IsValid_RejectsNamesMongoDbRefusesOnEveryPlatform(string databaseName)
    {
        DatabaseNameRules.IsValid(databaseName).Should().BeFalse();
    }

    [Fact]
    public void IsValid_RejectsNamesOf64BytesOrMore()
    {
        DatabaseNameRules.IsValid(new string('a', 63)).Should().BeTrue();
        DatabaseNameRules.IsValid(new string('a', 64)).Should().BeFalse();
        DatabaseNameRules.IsValid(new string('å', 32)).Should().BeFalse("the limit is in UTF-8 bytes, and å takes two");
    }

    [Fact]
    public void IsInvalidNamespace_IgnoresOtherExceptions()
    {
        DatabaseNameRules.IsInvalidNamespace(new TimeoutException()).Should().BeFalse();
        DatabaseNameRules.IsInvalidNamespace(null).Should().BeFalse();
    }
}
