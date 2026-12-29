using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson.Serialization;

namespace Tharga.MongoDB.Internals;

/// <summary>
/// Finds the <see cref="SubDocumentBase"/> instances in a document, for <see cref="PersistableEntityBase.NeedsCleaning"/>.
/// Members are taken from the driver's class map, so only stored members are read and computed properties are never
/// called. The members that can hold a sub-document are worked out once per type.
/// </summary>
internal static class SubDocuments
{
    private static readonly ConcurrentDictionary<Type, Func<object, object>[]> _members = new();

    /// <summary>
    /// Walks every sub-document under <paramref name="node"/>, depth first. <paramref name="read"/> is set when one of
    /// them was read with fields its class does not map, <paramref name="held"/> when one still holds any.
    /// </summary>
    internal static void Walk(object node, ref bool read, ref bool held)
    {
        foreach (var getter in GetMembers(node.GetType()))
        {
            switch (getter(node))
            {
                case SubDocumentBase subDocument:
                    Visit(subDocument, ref read, ref held);
                    break;
                case IEnumerable items:
                    foreach (var item in items)
                    {
                        if (item is SubDocumentBase element) Visit(element, ref read, ref held);
                    }
                    break;
            }
        }
    }

    private static void Visit(SubDocumentBase subDocument, ref bool read, ref bool held)
    {
        var extraFields = subDocument.ExtraFields;
        if (extraFields != null)
        {
            read = true;
            if (extraFields.Count > 0) held = true;
        }

        Walk(subDocument, ref read, ref held);
    }

    private static Func<object, object>[] GetMembers(Type type)
    {
        if (_members.TryGetValue(type, out var members)) return members;

        // A type the driver has no class map for was not read through one, so nothing in it came from a document.
        // Looking it up would register a class map as a side effect; not cached, as it may be read later.
        if (!BsonClassMap.IsClassMapRegistered(type)) return [];

        members = BsonClassMap.LookupClassMap(type).AllMemberMaps
            .Where(x => CanHoldSubDocument(x.MemberType))
            .Select(x => x.Getter)
            .ToArray();
        return _members.GetOrAdd(type, members);
    }

    private static bool CanHoldSubDocument(Type type)
    {
        if (typeof(SubDocumentBase).IsAssignableFrom(type)) return true;
        if (type == typeof(string)) return false;

        // ReSharper disable once PossibleNullReferenceException -- callers pass a member or element type, never null
        return (type.IsInterface ? type.GetInterfaces().Append(type) : type.GetInterfaces())
            .Where(x => x.IsGenericType && x.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            .Any(x => typeof(SubDocumentBase).IsAssignableFrom(x.GetGenericArguments()[0]));
    }
}
