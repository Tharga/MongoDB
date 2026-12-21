using AwesomeAssertions;
using MongoDB.Driver;
using Tharga.MongoDB.Tests.Support;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// The implicit conversion from the driver's FindOptions keeps what Options can carry. No server: kept apart from
/// OptionsCollationTests, whose cleanup drops a database.
/// </summary>
public class OptionsConversionTests
{
    [Fact]
    public void FromFindOptions_KeepsSortLimitSkipAndCollation()
    {
        var sort = Builders<TestEntity>.Sort.Ascending(x => x.Value);
        var collation = new Collation("sv", strength: CollationStrength.Secondary);

        Options<TestEntity> options = new FindOptions<TestEntity> { Sort = sort, Limit = 5, Skip = 10, Collation = collation };

        options.Sort.Should().BeSameAs(sort);
        options.Limit.Should().Be(5);
        options.Skip.Should().Be(10);
        options.Collation.Should().BeSameAs(collation);
    }
}
