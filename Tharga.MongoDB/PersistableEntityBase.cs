using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using MongoDB.Bson.Serialization.Attributes;
using Tharga.MongoDB.Internals;

namespace Tharga.MongoDB;

[BsonIgnoreExtraElements]
public abstract record PersistableEntityBase : ISupportInitialize
{
    [BsonExtraElements]
    protected Dictionary<string, object> CatchAll { get; init; }

    /// <summary>
    /// True when the document held fields the class does not map and <see cref="EndInit"/> handled them, so writing
    /// the entity back stores it without them. False while unknown fields are held under
    /// <see cref="UnknownFieldHandling.Warn"/>: writing back from an instance that does not know them could overwrite
    /// a newer writer's changes.
    /// </summary>
    public virtual bool NeedsCleaning()
    {
        if (CatchAll == null) return false;
        return !(CatchAll.Count > 0 && UnknownFields.Handling == UnknownFieldHandling.Warn);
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
        if (CatchAll == null) return;

        if (CatchAll.Any())
        {
            if (UnknownFields.Handling == UnknownFieldHandling.Warn)
            {
                UnknownFields.Report(GetType(), CatchAll.Keys);
                return;
            }

            var message = $"There are {CatchAll.Count} unhandled fields for entity '{GetType().Name}'. One example is '{CatchAll.First().Key}'. If a field is removed or changed the action fo that field needs to be explicitly handled.";
            throw new InvalidOperationException(message);
        }
    }
}