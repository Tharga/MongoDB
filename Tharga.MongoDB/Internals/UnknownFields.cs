using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;

namespace Tharga.MongoDB.Internals;

/// <summary>
/// Process-wide handling of document fields an entity class does not know. <see cref="PersistableEntityBase.EndInit"/>
/// runs inside the BSON deserializer, which has no connection or collection context, so the setting cannot be per
/// connection. <c>AddMongoDB</c> sets <see cref="Handling"/>; <c>UseMongoDB</c> sets <see cref="Logger"/>.
/// </summary>
internal static class UnknownFields
{
    private static readonly ConcurrentDictionary<(Type Type, string FieldName), byte> _logged = new();

    internal static UnknownFieldHandling Handling { get; set; } = UnknownFieldHandling.Throw;

    internal static ILogger Logger { get; set; }

    /// <summary>
    /// What <c>EndInit</c> of an entity or a sub-document does with the fields left in its catch-all once the class
    /// has handled the ones it knows: nothing when none are left, otherwise log and keep them under
    /// <see cref="UnknownFieldHandling.Warn"/>, or throw.
    /// </summary>
    internal static void HandleRemaining(Type type, string kind, Dictionary<string, object> catchAll)
    {
        if (catchAll == null || catchAll.Count == 0) return;

        if (Handling == UnknownFieldHandling.Warn)
        {
            Report(type, catchAll.Keys);
            return;
        }

        var message = $"There are {catchAll.Count} unhandled fields for {kind} '{type.Name}'. One example is '{catchAll.First().Key}'. If a field is removed or changed the action for that field needs to be explicitly handled.";
        throw new InvalidOperationException(message);
    }

    /// <summary>
    /// Logs each field once per type, at Warning. A field seen before there is a logger is not marked as logged, so it
    /// is logged the first time it is seen after <c>UseMongoDB</c>.
    /// </summary>
    internal static void Report(Type type, IEnumerable<string> fieldNames)
    {
        var logger = Logger;
        if (logger == null) return;

        foreach (var fieldName in fieldNames)
        {
            if (!_logged.TryAdd((type, fieldName), 0)) continue;

            logger.LogWarning("Type {type} read a document with the field {field}, which the class does not know. The field is kept and written back with the document; this is logged once per type and field. [action: Database, operation: {operation}]", type.FullName, fieldName, nameof(PersistableEntityBase.EndInit));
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
