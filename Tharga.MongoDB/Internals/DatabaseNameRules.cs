using System;
using System.Text;
using MongoDB.Driver;

namespace Tharga.MongoDB.Internals;

/// <summary>
/// MongoDB's database-name restrictions, as far as they hold on every server platform. A Windows server also
/// refuses <c>*&lt;&gt;:|?</c>; those are left to the server, which answers with <see cref="InvalidNamespaceCode"/>.
/// </summary>
internal static class DatabaseNameRules
{
    private const int MaxNameBytes = 63;
    private const int InvalidNamespaceCode = 73;
    private static readonly char[] ForbiddenCharacters = ['/', '\\', '.', ' ', '"', '$', '\0'];

    public static bool IsValid(string databaseName)
    {
        return !string.IsNullOrEmpty(databaseName)
               && databaseName.IndexOfAny(ForbiddenCharacters) < 0
               && Encoding.UTF8.GetByteCount(databaseName) <= MaxNameBytes;
    }

    public static bool IsInvalidNamespace(Exception exception)
    {
        return exception is MongoCommandException { Code: InvalidNamespaceCode };
    }
}
