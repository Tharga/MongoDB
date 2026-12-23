using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;

namespace Tharga.MongoDB.Internals;

/// <summary>
/// Process-wide handling of document fields an entity class does not know. <see cref="PersistableEntityBase.EndInit"/>
/// runs inside the BSON deserializer, which has no connection or collection context, so the setting cannot be per
/// connection. <c>AddMongoDB</c> sets <see cref="Handling"/>; <c>UseMongoDB</c> sets <see cref="Logger"/>.
/// </summary>
internal static class UnknownFields
{
    private static readonly ConcurrentDictionary<(Type EntityType, string FieldName), byte> _logged = new();

    internal static UnknownFieldHandling Handling { get; set; } = UnknownFieldHandling.Throw;

    internal static ILogger Logger { get; set; }

    /// <summary>
    /// Logs each field once per entity type, at Warning. A field seen before there is a logger is not marked as
    /// logged, so it is logged the first time it is seen after <c>UseMongoDB</c>.
    /// </summary>
    internal static void Report(Type entityType, IEnumerable<string> fieldNames)
    {
        var logger = Logger;
        if (logger == null) return;

        foreach (var fieldName in fieldNames)
        {
            if (!_logged.TryAdd((entityType, fieldName), 0)) continue;

            logger.LogWarning("Entity {entityType} read a document with the field {field}, which the class does not know. The field is kept on the entity and written back with it; this is logged once per entity type and field. [action: Database, operation: {operation}]", entityType.FullName, fieldName, nameof(PersistableEntityBase.EndInit));
        }
    }

    /// <summary>
    /// For tests: forget which fields have been logged.
    /// </summary>
    internal static void ResetLogged()
    {
        _logged.Clear();
    }
}
