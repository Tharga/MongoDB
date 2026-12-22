namespace Tharga.MongoDB;

/// <summary>
/// What happens when a document holds a field the entity class does not know.
/// </summary>
public enum UnknownFieldHandling
{
    /// <summary>
    /// Reading the document throws an <see cref="System.InvalidOperationException"/> naming the entity and a field.
    /// The default: a field nobody handles is a mistake to fix, by handling it in the entity's <c>EndInit</c>.
    /// </summary>
    Throw,

    /// <summary>
    /// The document is read, and each unknown field is logged once per entity type and field name, at Warning.
    /// The fields stay on the entity, so writing it back keeps them, and the entity does not count as needing
    /// cleaning. Use it where a newer version of the application may write fields an older one does not know yet,
    /// as during a rolling deploy.
    /// </summary>
    Warn
}
