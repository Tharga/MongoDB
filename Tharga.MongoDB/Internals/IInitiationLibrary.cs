using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Tharga.MongoDB.Internals;

public interface IInitiationLibrary
{
    bool ShouldInitiate(string serverName, string databaseName, string collectionName);

    /// <summary>
    /// Forgets that the collection was initiated, so the next <see cref="ShouldInitiate"/> returns true again.
    /// Called when initiation throws, so the next access retries instead of running on an uninitiated collection.
    /// </summary>
    void ResetInitiation(string serverName, string databaseName, string collectionName);

    /// <summary>
    /// Runs <paramref name="assure"/> unless the collection's indexes are already assured in this process.
    /// Concurrent callers wait for the assurance in progress, so no write runs before the declared indexes
    /// exist. A failed assurance is forgotten, so the next call tries again, and the callers that waited for
    /// it get its exception. After <see cref="RecheckInitiateIndex"/>, the next call runs
    /// <paramref name="assure"/> again without holding other callers. With <paramref name="force"/> it always
    /// runs, after any assurance in progress, without holding other callers.
    /// </summary>
    /// <returns>True when this call ran <paramref name="assure"/>.</returns>
    Task<bool> AssureIndexAsync(string serverName, string databaseName, string collectionName, Func<Task> assure, bool force = false);

    /// <summary>
    /// Marks the collection's indexes as not assured and forgets its recorded index failures, so the next
    /// write assures the declared indexes again, and concurrent writes wait for it. Called when the
    /// collection is dropped. No-op for a collection that has not been initiated.
    /// </summary>
    void ResetIndexAssured(string serverName, string databaseName, string collectionName);

    /// <summary>
    /// Records that the given index operation failed for this collection. Idempotent on
    /// (operation, name); repeated calls overwrite the captured <paramref name="errorMessage"/>
    /// with the latest one so consumers see the most recent reason. <paramref name="isUnique"/> marks a
    /// declared unique index, which is what the unique-index health check reports.
    /// </summary>
    void AddFailedInitiateIndex(string serverName, string databaseName, string collectionName, IndexFailOperation operation, string indexName, string errorMessage, bool isUnique = false);

    /// <summary>
    /// Returns true when this collection has at least one failed index recorded, and then lets the next
    /// <see cref="AssureIndexAsync"/> run again.
    /// </summary>
    bool RecheckInitiateIndex(string serverName, string databaseName, string collectionName);

    /// <summary>
    /// Returns the recorded failures for this collection. Empty when none have been recorded.
    /// </summary>
    IReadOnlyList<IndexFailure> GetFailedIndices(string serverName, string databaseName, string collectionName);

    /// <summary>
    /// Removes the single <c>(operation, indexName)</c> entry from this collection's
    /// failed-index set. Called by the per-index success paths after a successful
    /// <c>CreateOneAsync</c> / <c>DropOneAsync</c> so the in-memory state stays in sync
    /// with reality. No-op when the entry isn't present.
    /// </summary>
    void ClearFailedIndex(string serverName, string databaseName, string collectionName, IndexFailOperation operation, string indexName);

    /// <summary>
    /// Returns the <c>(serverName, databaseName, collectionName)</c> keys of collections
    /// that currently have at least one failed index recorded. Used by
    /// <see cref="IDatabaseMonitor.GetCollectionsWithFailedIndices"/> and the optional
    /// background sweep. Empty in the steady state.
    /// </summary>
    IReadOnlyList<(string ServerName, string DatabaseName, string CollectionName)> GetCollectionsWithFailures();
}
