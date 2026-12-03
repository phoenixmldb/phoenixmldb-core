namespace PhoenixmlDb.Core.Schema;

/// <summary>
/// The one route by which a schema document that the host did not supply is read: a root schema
/// named by URI, and every document reached from any schema by <c>xs:include</c>,
/// <c>xs:import</c> or <c>xs:redefine</c>.
/// </summary>
/// <remarks>
/// <para>
/// Nothing in the layer opens a file or a connection itself. Whatever a host's rules are — a
/// resource policy, an allow list, a database's access policy, a server's settings — they are
/// enforced here, in one place, for the whole closure of a schema and not only for its root.
/// </para>
/// <para>
/// A <see cref="SchemaSource"/> registered for a URI is served without asking the gate: the host
/// supplied that content, so there is nothing to fetch.
/// </para>
/// <para>
/// For one compilation each document is opened at most once, so a gate may count what it opens
/// against a budget. An exception a gate throws reaches the caller of the compilation unchanged.
/// </para>
/// </remarks>
public interface ISchemaAccessGate
{
    /// <summary>
    /// Names the rules this gate applies, to keep the compiled schemas of differently configured
    /// gates apart in a cache. It is not what protects a document. A cached schema is given to a
    /// request only if the request supplies each document a <see cref="SchemaSource"/> supplied
    /// when it was compiled, and its own gate object admits every other document: by opening it
    /// for that compilation, or by its answers to <see cref="GetVersionAsync"/>. Within
    /// <see cref="SchemaCacheOptions.CheckInterval"/> such an admission may be used again.
    /// <see cref="Identity"/> must stay the same during a request, which can read it more than
    /// once.
    /// </summary>
    /// <remarks>
    /// <para>
    /// All gates and sources used with one cache must mean the same content by the same URI and
    /// version, whatever their identities, and by every accepted spelling of a URI that has one
    /// <see cref="System.Uri.AbsoluteUri"/>. Each spelling must also have the same version. Use
    /// separate caches where that is not so.
    /// </para>
    /// <para>
    /// A root that no catalog maps is asked for as its caller spells it. One that a catalog maps
    /// is asked for by the absolute URI it is mapped to, with the location as its caller spells
    /// it. Every other document is asked for by its absolute URI.
    /// </para>
    /// <para>
    /// An admission that may be used again is also used for another spelling of a root that finds
    /// the same cached schema. The gate object is not asked about that spelling until the
    /// admission can no longer be used. Where the rules go by the spelling, use a
    /// <see cref="SchemaCacheOptions.CheckInterval"/> of zero, or a gate object for each request.
    /// </para>
    /// <para>
    /// A gate can be called on another thread than the one that asks for the schema. Nothing is
    /// promised about which one. It must not call the cache that is calling it and wait for the
    /// answer, or wait for a lock that the cache's caller holds. The cache's limits do not prevent
    /// a deadlock, and do not limit what a gate does.
    /// </para>
    /// </remarks>
    string Identity { get; }

    /// <summary>Opens the document, or refuses it.</summary>
    /// <returns>
    /// The document, or null when the gate does not admit it or it does not exist. The two are
    /// reported alike, so a refusal does not reveal whether the document is there.
    /// </returns>
    ValueTask<SchemaDocumentContent?> OpenAsync(SchemaDocumentRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// The current version token of the document, without its content: what
    /// <see cref="OpenAsync"/> would give as <see cref="SchemaDocumentContent.Version"/> now.
    /// </summary>
    /// <remarks>
    /// A cache that is given null compiles for the request alone, which asks
    /// <see cref="OpenAsync"/>. An exception goes to the request, which does not compile then.
    /// </remarks>
    /// <returns>The token, or null when the gate does not admit the document or it does not exist.</returns>
    ValueTask<string?> GetVersionAsync(SchemaDocumentRequest request, CancellationToken cancellationToken);
}

/// <summary>A schema document the layer needs to read.</summary>
/// <param name="Uri">The absolute URI of the document.</param>
/// <param name="Location">
/// The location as it was written: the <c>schemaLocation</c> of the reference, the namespace of
/// an import without one, or for a root the URI the caller gave, also where a catalog maps it.
/// </param>
/// <param name="Referrer">The document that refers to this one, or null for a root.</param>
public readonly record struct SchemaDocumentRequest(Uri Uri, string Location, Uri? Referrer)
{
    /// <summary>True for a schema the caller asked for; false for one that a schema refers to.</summary>
    public bool IsRoot => Referrer is null;
}

/// <summary>A schema document as a gate opened it.</summary>
public sealed class SchemaDocumentContent
{
    /// <param name="content">The document. The layer disposes it.</param>
    /// <param name="version">
    /// A token that must change when the content does, such as a hash, a version id or a strong
    /// ETag. A file's size and modification time can serve where every change to the file
    /// changes one of them.
    /// </param>
    public SchemaDocumentContent(Stream content, string version)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrEmpty(version);
        Content = content;
        Version = version;
    }

    /// <summary>The document.</summary>
    public Stream Content { get; }

    /// <summary>A token that changes when the content does.</summary>
    public string Version { get; }
}
