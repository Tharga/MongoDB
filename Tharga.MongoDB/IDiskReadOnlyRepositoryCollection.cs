using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using MongoDB.Driver;

namespace Tharga.MongoDB;

public interface IReadOnlyRepositoryCollection
{
    Task<long> GetSizeAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// This is a common interface for basic function that would be implemented in lockable collection.
/// </summary>
/// <typeparam name="TEntity"></typeparam>
/// <typeparam name="TKey"></typeparam>
public interface IReadOnlyRepositoryCollection<TEntity, TKey> : IReadOnlyRepositoryCollection
    where TEntity : EntityBase<TKey>
{
    //Read
    IAsyncEnumerable<TEntity> GetAsync(Expression<Func<TEntity, bool>> predicate = null, Options<TEntity> options = null, CancellationToken cancellationToken = default);
    IAsyncEnumerable<TEntity> GetAsync(FilterDefinition<TEntity> filter, Options<TEntity> options = null, CancellationToken cancellationToken = default);

    IAsyncEnumerable<T> GetProjectionAsync<T>(Expression<Func<TEntity, bool>> predicate = null, Options<TEntity> options = null, CancellationToken cancellationToken = default);
    IAsyncEnumerable<T> GetProjectionAsync<T>(FilterDefinition<TEntity> filter, Options<TEntity> options = null, CancellationToken cancellationToken = default);

    Task<Result<TEntity, TKey>> GetManyAsync(Expression<Func<TEntity, bool>> predicate = null, Options<TEntity> options = null, CancellationToken cancellationToken = default);
    Task<Result<TEntity, TKey>> GetManyAsync(FilterDefinition<TEntity> filter, Options<TEntity> options = null, CancellationToken cancellationToken = default);

    Task<Result<T>> GetManyProjectionAsync<T>(Expression<Func<TEntity, bool>> predicate = null, Options<TEntity> options = null, CancellationToken cancellationToken = default);
    Task<Result<T>> GetManyProjectionAsync<T>(FilterDefinition<TEntity> filter, Options<TEntity> options = null, CancellationToken cancellationToken = default);

    Task<TEntity> GetOneAsync(TKey id, CancellationToken cancellationToken = default);
    Task<TEntity> GetOneAsync(Expression<Func<TEntity, bool>> predicate, OneOption<TEntity> options = null, CancellationToken cancellationToken = default);
    Task<TEntity> GetOneAsync(FilterDefinition<TEntity> filter, OneOption<TEntity> options = null, CancellationToken cancellationToken = default);

    Task<long> CountAsync(Expression<Func<TEntity, bool>> predicate = default, CancellationToken cancellationToken = default);
    Task<long> CountAsync(FilterDefinition<TEntity> filter, CancellationToken cancellationToken = default);

    //Read a derived type (#180)
    //A collection typed on a base type can hold a hierarchy: every document carries its type in "_t". These reads
    //return the documents of one branch, TDerived and the types derived from it, typed as TDerived, with a filter, sort
    //and paging on TDerived's own members. A derived type is matched once it is registered, so list the collection's
    //types in Types, as reading them through the base type needs too.

    /// <summary>Streams the documents that are <typeparamref name="TDerived"/> or derive from it.</summary>
    IAsyncEnumerable<TDerived> GetAsync<TDerived>(Expression<Func<TDerived, bool>> predicate = null, Options<TDerived> options = null, CancellationToken cancellationToken = default) where TDerived : TEntity;
    /// <summary>Streams the documents that are <typeparamref name="TDerived"/> or derive from it.</summary>
    IAsyncEnumerable<TDerived> GetAsync<TDerived>(FilterDefinition<TDerived> filter, Options<TDerived> options = null, CancellationToken cancellationToken = default) where TDerived : TEntity;

    /// <summary>A page of the documents that are <typeparamref name="TDerived"/> or derive from it; the total counts the same documents.</summary>
    Task<Result<TDerived, TKey>> GetManyAsync<TDerived>(Expression<Func<TDerived, bool>> predicate = null, Options<TDerived> options = null, CancellationToken cancellationToken = default) where TDerived : TEntity;
    /// <summary>A page of the documents that are <typeparamref name="TDerived"/> or derive from it; the total counts the same documents.</summary>
    Task<Result<TDerived, TKey>> GetManyAsync<TDerived>(FilterDefinition<TDerived> filter, Options<TDerived> options = null, CancellationToken cancellationToken = default) where TDerived : TEntity;

    /// <summary>The document with the id, or null when there is none or it is not a <typeparamref name="TDerived"/>.</summary>
    Task<TDerived> GetOneAsync<TDerived>(TKey id, CancellationToken cancellationToken = default) where TDerived : TEntity;
    /// <summary>One document that is <typeparamref name="TDerived"/> or derives from it.</summary>
    Task<TDerived> GetOneAsync<TDerived>(Expression<Func<TDerived, bool>> predicate = null, OneOption<TDerived> options = null, CancellationToken cancellationToken = default) where TDerived : TEntity;
    /// <summary>One document that is <typeparamref name="TDerived"/> or derives from it.</summary>
    Task<TDerived> GetOneAsync<TDerived>(FilterDefinition<TDerived> filter, OneOption<TDerived> options = null, CancellationToken cancellationToken = default) where TDerived : TEntity;

    /// <summary>Counts the documents that are <typeparamref name="TDerived"/> or derive from it.</summary>
    Task<long> CountAsync<TDerived>(Expression<Func<TDerived, bool>> predicate = null, CancellationToken cancellationToken = default) where TDerived : TEntity;
    /// <summary>Counts the documents that are <typeparamref name="TDerived"/> or derive from it.</summary>
    Task<long> CountAsync<TDerived>(FilterDefinition<TDerived> filter, CancellationToken cancellationToken = default) where TDerived : TEntity;

    /// <summary>
    /// Returns an estimated count of documents in the collection using metadata.
    /// This is very fast but may not be perfectly accurate.
    /// </summary>
    Task<long> EstimatedCountAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Computes the sum of a numeric field server-side.
    /// </summary>
    Task<decimal> SumAsync(Expression<Func<TEntity, decimal>> field, Expression<Func<TEntity, bool>> predicate = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Computes the average of a numeric field server-side.
    /// </summary>
    Task<decimal> AvgAsync(Expression<Func<TEntity, decimal>> field, Expression<Func<TEntity, bool>> predicate = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Computes the minimum value of a field server-side.
    /// </summary>
    Task<TField> MinAsync<TField>(Expression<Func<TEntity, TField>> field, Expression<Func<TEntity, bool>> predicate = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Computes the maximum value of a field server-side.
    /// </summary>
    Task<TField> MaxAsync<TField>(Expression<Func<TEntity, TField>> field, Expression<Func<TEntity, bool>> predicate = null, CancellationToken cancellationToken = default);

    //Other

    /// <summary>
    /// Entities that needs cleaning.
    /// </summary>
    /// <returns></returns>
    IAsyncEnumerable<TEntity> GetDirtyAsync();

    /// <summary>
    /// Indices that have failed to be created or dropped on this collection within
    /// the current process, with the most recent error message captured for each.
    /// Empty when no failures have been recorded. In-process scope; cross-process
    /// persistence is a planned follow-up.
    /// </summary>
    IReadOnlyList<IndexFailure> GetFailedIndices();
}

public interface IDiskReadOnlyRepositoryCollection<TEntity, TKey> : IReadOnlyRepositoryCollection<TEntity, TKey>
    where TEntity : EntityBase<TKey>
{
    [Obsolete($"Use {nameof(GetManyAsync)} instead. This method will be deprecated.")]
    Task<Result<TEntity, TKey>> QueryAsync(Expression<Func<TEntity, bool>> predicate = null, Options<TEntity> options = null, CancellationToken cancellationToken = default);

    [Obsolete($"Use {nameof(GetManyAsync)} instead. This method will be deprecated.")]
    Task<Result<TEntity, TKey>> QueryAsync(FilterDefinition<TEntity> filter, Options<TEntity> options = null, CancellationToken cancellationToken = default);
}