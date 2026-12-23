using System.Collections.Generic;
using System.ComponentModel;
using MongoDB.Bson.Serialization.Attributes;
using Tharga.MongoDB.Internals;

namespace Tharga.MongoDB;

/// <summary>
/// Base for a sub-document: a class stored inside an entity's document, as a single member or in an array or list.
/// It gets what <see cref="PersistableEntityBase"/> gives the entity: fields the class does not map are put in
/// <see cref="CatchAll"/>, <see cref="EndInit"/> runs once it is read, and <see cref="UnknownFieldHandling"/> decides
/// what happens to fields still left. The entity's <see cref="PersistableEntityBase.NeedsCleaning"/> counts its
/// sub-documents, so the clean feature migrates fields removed from them too.
/// </summary>
/// <remarks>
/// A sub-document is found through members of the entity, or of another sub-document, whose declared type derives
/// from this, or is an array, list or other <see cref="IEnumerable{T}"/> of such a type. One held in a member declared
/// as <see cref="object"/>, an interface or a dictionary, or inside a class that does not derive from this, is not.
/// </remarks>
[BsonIgnoreExtraElements]
public abstract record SubDocumentBase : ISupportInitialize
{
    /// <summary>
    /// Fields of the stored sub-document that the class does not map. What is left here is written back with it.
    /// </summary>
    [BsonExtraElements]
    protected Dictionary<string, object> CatchAll { get; init; }

    internal Dictionary<string, object> ExtraFields => CatchAll;

    public virtual void BeginInit()
    {
    }

    /// <summary>
    /// Called after the sub-document is read. Fields the class does not map are in <see cref="CatchAll"/>: override
    /// this to handle them (take each one out once dealt with), then call the base. What the base does with any field
    /// still left depends on <see cref="UnknownFieldHandling"/>: it throws (the default; the driver reports it as a
    /// <see cref="System.FormatException"/> naming the member and the entity), or logs it once and keeps it.
    /// </summary>
    public virtual void EndInit()
    {
        UnknownFields.HandleRemaining(GetType(), "sub-document", CatchAll);
    }
}
