using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using MongoDB.Bson.Serialization.Attributes;
using Tharga.MongoDB.Internals;

namespace Tharga.MongoDB;

[BsonIgnoreExtraElements]
public abstract record PersistableEntityBase : ISupportInitialize
{
    [BsonExtraElements]
    protected Dictionary<string, object> CatchAll { get; init; }

    /// <summary>
    /// True when the document held fields the classes do not map, on the entity or in any of its
    /// <see cref="SubDocumentBase"/> sub-documents, and their <c>EndInit</c> handled them, so writing the entity back
    /// stores it without them. False while an unknown field is held anywhere in the document under
    /// <see cref="UnknownFieldHandling.Warn"/>: writing back from an instance that does not know it could overwrite a
    /// newer writer's changes.
    /// </summary>
    public virtual bool NeedsCleaning()
    {
        var read = CatchAll != null;
        var held = CatchAll is { Count: > 0 };
        SubDocuments.Walk(this, ref read, ref held);

        return read && !(held && UnknownFields.Handling == UnknownFieldHandling.Warn);
    }

    public virtual void BeginInit()
    {
    }

    /// <summary>
    /// Called after the document is read. Fields the class does not map are in <see cref="CatchAll"/>: override this
    /// to handle them (take each one out once dealt with), then call the base. What the base does with any field
    /// still left depends on <see cref="UnknownFieldHandling"/>: it throws (the default), or logs it once and keeps it.
    /// </summary>
    public virtual void EndInit()
    {
        UnknownFields.HandleRemaining(GetType(), "entity", CatchAll);
    }
}