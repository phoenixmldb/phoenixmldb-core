using System.Xml.Schema;

namespace PhoenixmlDb.Core.Schema;

/// <summary>One document of a compiled schema, and the version of it that was compiled.</summary>
/// <param name="Uri">
/// The absolute URI of the document. It is made again from its <see cref="System.Uri.AbsoluteUri"/>,
/// so its <see cref="System.Uri.OriginalString"/> can be spelled in another way than it was given.
/// </param>
/// <param name="Version">The token its <see cref="SchemaSource"/> or the gate gave for its content.</param>
public readonly record struct SchemaDocumentVersion(Uri Uri, string Version);

/// <summary>
/// A schema compiled from one or more root documents and everything they include, import or
/// redefine. It does not change: a schema whose documents change is compiled again, into a new
/// instance.
/// </summary>
public sealed class CompiledSchema
{
    internal CompiledSchema(XmlSchemaSet schemaSet, IReadOnlyList<Uri> roots,
        IReadOnlyList<SchemaDocumentVersion> documents, IReadOnlyList<SchemaDiagnostic> warnings, string gateIdentity,
        IReadOnlyDictionary<string, SchemaDocumentRequest> requests, TimeSpan? patternMatchTimeout = null)
    {
        PatternMatchTimeout = patternMatchTimeout;
        Requests = requests;
        SchemaSet = schemaSet;
        Roots = roots;
        Documents = documents;
        Warnings = warnings;
        GateIdentity = gateIdentity;
    }

    /// <summary>
    /// The compiled set, for validating against. It is shared: many threads validate against it at
    /// once, which is safe only while nobody changes it. <b>Do not add to it, remove from it or
    /// compile it again.</b>
    /// </summary>
    public XmlSchemaSet SchemaSet { get; }

    /// <summary>
    /// The documents the schema was asked for by, in the order they were given, with any that are
    /// given twice. Each is made again from its <see cref="Uri.AbsoluteUri"/>, so its
    /// <see cref="Uri.OriginalString"/> can be spelled in another way than it was given.
    /// </summary>
    public IReadOnlyList<Uri> Roots { get; }

    /// <summary>
    /// Every document that was read: the roots and the whole closure of what they refer to, each
    /// with the version that was compiled. A schema is out of date when any of them has changed,
    /// not only a root.
    /// </summary>
    public IReadOnlyList<SchemaDocumentVersion> Documents { get; }

    /// <summary>Warnings the compilation reported. A schema with errors is never constructed.</summary>
    public IReadOnlyList<SchemaDiagnostic> Warnings { get; }

    /// <summary>The request each document was read by, keyed by its absolute URI.</summary>
    internal IReadOnlyDictionary<string, SchemaDocumentRequest> Requests { get; }

    /// <summary>
    /// The absolute URIs of the documents a <see cref="SchemaSource"/> supplied; the gate opened
    /// the others. Null when that was not recorded, and then a cache does not reuse the schema.
    /// </summary>
    internal IReadOnlySet<string>? SourceDocuments { get; init; }

    /// <summary>The <see cref="ISchemaAccessGate.Identity"/> of the gate its documents were read through.</summary>
    public string GateIdentity { get; }

    /// <summary>
    /// The <see cref="SchemaCompileOptions.PatternMatchTimeout"/> the schema was compiled with:
    /// the most time one match of a pattern facet takes in a validation against it. Null for none.
    /// </summary>
    public TimeSpan? PatternMatchTimeout { get; }
}
