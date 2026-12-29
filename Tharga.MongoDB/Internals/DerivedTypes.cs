using System;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace Tharga.MongoDB.Internals;

/// <summary>
/// Turns a read of one derived type into a read of the base collection (#180): a filter on the discriminator, and the
/// derived type's own filter, sort and projection rendered for the base collection.
/// </summary>
internal static class DerivedTypes
{
    /// <summary>
    /// The documents that are <typeparamref name="TDerived"/> or a registered subtype of it, by their discriminator.
    /// Built at each call from the class maps registered then: the driver's <c>OfType</c> caches its list at the first
    /// call for a type, so a subtype registered later was never matched (and before any was registered, nothing was).
    /// Empty for the collection's own type, which is every document.
    /// </summary>
    public static FilterDefinition<TEntity> TypeFilter<TEntity, TDerived>() where TDerived : TEntity
    {
        if (typeof(TDerived) == typeof(TEntity)) return FilterDefinition<TEntity>.Empty;

        BsonClassMap.LookupClassMap(typeof(TDerived));
        var discriminators = BsonClassMap.GetRegisteredClassMaps()
            .Where(x => typeof(TDerived).IsAssignableFrom(x.ClassType) && x.Discriminator != null)
            .Select(x => x.Discriminator)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .Select(x => (BsonValue)x)
            .ToArray();

        var elementName = BsonSerializer.LookupDiscriminatorConvention(typeof(TEntity)).ElementName;
        return Builders<TEntity>.Filter.In(elementName, discriminators);
    }

    /// <summary>The type filter, and the derived type's own filter when there is one.</summary>
    public static FilterDefinition<TEntity> Filter<TEntity, TDerived>(FilterDefinition<TDerived> filter) where TDerived : TEntity
    {
        var typeFilter = TypeFilter<TEntity, TDerived>();
        if (filter == null) return typeFilter;

        var rendered = filter.Render(Args<TDerived>());
        return rendered.ElementCount == 0 ? typeFilter : typeFilter & new BsonDocumentFilterDefinition<TEntity>(rendered);
    }

    /// <summary>A sort on the derived type's members, for the base collection.</summary>
    public static SortDefinition<TEntity> Sort<TEntity, TDerived>(SortDefinition<TDerived> sort) where TDerived : TEntity
    {
        return sort == null ? null : new BsonDocumentSortDefinition<TEntity>(sort.Render(Args<TDerived>()));
    }

    /// <summary>A projection on the derived type's members, for the base collection, read back as the derived type.</summary>
    public static ProjectionDefinition<TEntity, TDerived> Projection<TEntity, TDerived>(ProjectionDefinition<TDerived> projection) where TDerived : TEntity
    {
        return projection == null ? null : new BsonDocumentProjectionDefinition<TEntity, TDerived>(projection.Render(Args<TDerived>()));
    }

    private static RenderArgs<T> Args<T>() => new(BsonSerializer.LookupSerializer<T>(), BsonSerializer.SerializerRegistry);
}
