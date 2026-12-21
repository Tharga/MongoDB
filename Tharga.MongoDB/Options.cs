using MongoDB.Driver;

namespace Tharga.MongoDB;

public record Options<TEntity>
{
    public ProjectionDefinition<TEntity> Projection { get; init; }
    public SortDefinition<TEntity> Sort { get; init; }
    public int? Limit { get; init; }
    public int? Skip { get; init; }
    public int? FetchSize { get; init; }

    /// <summary>
    /// The language rules for comparing strings, in the sort and in the filter. Without it MongoDB compares by code
    /// point, so in Swedish <c>Ä</c> sorts before <c>Å</c> and accented letters after <c>z</c>. For example
    /// <c>new Collation("sv")</c>, or <c>new Collation("sv", strength: CollationStrength.Secondary)</c> to also compare
    /// without regard to case. The count behind <c>TotalCount</c> uses it too. An index serves a collated sort only
    /// when it was built with the same collation.
    /// </summary>
    public Collation Collation { get; init; }

    public static implicit operator Options<TEntity>(FindOptions<TEntity> item)
    {
        return new Options<TEntity>
        {
            Limit = item.Limit,
            Sort = item.Sort,
            Skip = item.Skip,
            Collation = item.Collation,
        };
    }
}