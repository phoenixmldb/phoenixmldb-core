using System.Diagnostics.CodeAnalysis;

namespace PhoenixmlDb.Core.Schema;

/// <summary>
/// A <see cref="SchemaCache"/> could not do what was asked within its limits: all its compilations
/// were in use and there was no place to wait, or the request waited too long for a compilation
/// to start or for another request's to end. It says nothing about the schema: the same request
/// may succeed later.
/// </summary>
[SuppressMessage("Design", "CA1032:Implement standard exception constructors",
    Justification = "Only the cache makes it. It has one fixed message and no inner exception.")]
public sealed class SchemaCacheBusyException : Exception
{
    internal SchemaCacheBusyException()
        : base("The schema cache is too busy, or the request waited too long.")
    {
    }
}
