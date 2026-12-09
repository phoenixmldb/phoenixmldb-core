using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml;
using PhoenixmlDb.Core;
using PhoenixmlDb.Xdm.Nodes;

namespace PhoenixmlDb.Xdm.Parsing;

/// <summary>
/// Serializes XDM node trees back to XML text, completing the round-trip from
/// <see cref="XmlDocumentParser"/> (parse) to in-memory XDM to XML output.
/// </summary>
/// <remarks>
/// <para>
/// <b>Round-trip fidelity:</b> The serializer preserves namespace prefixes, attribute order,
/// and namespace declarations from the original parse. Combined with <see cref="XmlDocumentParser"/>,
/// this enables a parse-modify-serialize workflow where the output closely matches the input
/// (modulo XML declaration differences and whitespace normalization).
/// </para>
/// <para>
/// <b>Namespace handling:</b> Namespace URIs are stored as interned <see cref="NamespaceId"/>
/// values in XDM nodes. The serializer uses the provided <c>namespaceResolver</c> function to
/// convert them back to URI strings, and writes namespace declarations based on each element's
/// <see cref="XdmElement.NamespaceDeclarations"/>.
/// </para>
/// <para>
/// <b>Node resolution:</b> Since XDM nodes reference their children by <see cref="NodeId"/>,
/// the serializer requires a <c>nodeResolver</c> function to look up child nodes. This is
/// typically provided by the storage layer.
/// </para>
/// </remarks>
/// <example>
/// Serializing a parsed document back to XML:
/// <code>
/// var serializer = new XmlSerializer(
///     nodeResolver: id => nodeTable[id],
///     namespaceResolver: nsId => namespaceTable.Resolve(nsId),
///     indent: true);
///
/// string xml = serializer.Serialize(parseResult.Document);
/// </code>
/// </example>
public sealed class XmlSerializer
{
    private readonly Func<NodeId, XdmNode?> _nodeResolver;
    private readonly Func<NamespaceId, string?> _namespaceResolver;
    private readonly XmlWriterSettings _settings;

    /// <summary>
    /// Creates a new XML serializer with the specified resolution functions.
    /// </summary>
    /// <param name="nodeResolver">
    /// Function to resolve <see cref="NodeId"/> references to <see cref="XdmNode"/> instances.
    /// Returns <c>null</c> if the node is not found (which causes it to be silently skipped).
    /// </param>
    /// <param name="namespaceResolver">
    /// Function to resolve <see cref="NamespaceId"/> values back to namespace URI strings.
    /// Returns <c>null</c> if the namespace is not found (treated as no namespace).
    /// </param>
    /// <param name="indent">
    /// When <c>true</c> (the default), the output XML is indented for readability.
    /// Pass <c>false</c> for compact output.
    /// </param>
    public XmlSerializer(
        Func<NodeId, XdmNode?> nodeResolver,
        Func<NamespaceId, string?> namespaceResolver,
        bool indent = true)
    {
        _nodeResolver = nodeResolver;
        _namespaceResolver = namespaceResolver;
        _settings = new XmlWriterSettings
        {
            Indent = indent,
            OmitXmlDeclaration = false,
            Encoding = Encoding.UTF8,
            // NewLineChars defaults to Environment.NewLine, so indented output was CRLF on
            // Windows and LF elsewhere: the same document serialized to different bytes per OS.
            // Same fix as phoenixmldb-xslt#249 and phoenixmldb-xquery#142.
            // Entitize, not Replace: Replace wrote a carriage return in text as a line feed,
            // so the text changed when the output was parsed again.
            NewLineHandling = NewLineHandling.Entitize,
            NewLineChars = "\n",
        };
    }

    /// <summary>
    /// Serializes a complete <see cref="XdmDocument"/> to an XML string, including the
    /// XML declaration.
    /// </summary>
    /// <param name="document">The document node to serialize.</param>
    /// <returns>The XML string representation of the document.</returns>
    public string Serialize(XdmDocument document)
    {
        using var sw = new Utf8StringWriter();
        using var writer = XmlWriter.Create(sw, _settings);

        writer.WriteStartDocument();

        foreach (var childId in document.Children)
        {
            var child = _nodeResolver(childId);
            if (child != null)
                SerializeNode(writer, child);
        }

        writer.WriteEndDocument();
        writer.Flush();

        return sw.ToString();
    }

    /// <summary>
    /// Serializes a single <see cref="XdmNode"/> (and its subtree) to an XML string fragment.
    /// </summary>
    /// <param name="node">The node to serialize. If this is an element, its entire subtree is included.</param>
    /// <returns>The XML string representation of the node.</returns>
    public string Serialize(XdmNode node)
    {
        using var sw = new Utf8StringWriter();
        using var writer = XmlWriter.Create(sw, _settings);

        SerializeNode(writer, node);
        writer.Flush();

        return sw.ToString();
    }

    /// <summary>
    /// Serializes a complete <see cref="XdmDocument"/> to a <see cref="TextWriter"/>,
    /// for streaming output without buffering the entire XML string in memory.
    /// </summary>
    /// <param name="document">The document node to serialize.</param>
    /// <param name="textWriter">The writer to receive the XML output.</param>
    public void Serialize(XdmDocument document, TextWriter textWriter)
    {
        using var writer = XmlWriter.Create(textWriter, _settings);

        writer.WriteStartDocument();

        foreach (var childId in document.Children)
        {
            var child = _nodeResolver(childId);
            if (child != null)
                SerializeNode(writer, child);
        }

        writer.WriteEndDocument();
        writer.Flush();
    }

    /// <summary>
    /// Writes a node and its subtree. The open elements are kept in a stack of the serializer's
    /// own, one entry per level. With one call per level, a deep document used the thread's stack
    /// for every level, and on a small stack it overflowed and ended the process (2,000 levels on
    /// 512 KB). The writer calls and their order are the same as with the calls per level.
    /// </summary>
    private void SerializeNode(XmlWriter writer, XdmNode node)
    {
        if (!WriteStart(writer, node, out var children))
            return;
        var open = new Stack<OpenNode>();
        open.Push(new OpenNode(children, node is XdmElement, 0));
        while (open.Count > 0)
        {
            var current = open.Pop();
            if (current.Next == current.Children.Count)
            {
                if (current.IsElement)
                    writer.WriteEndElement();
                continue;
            }
            open.Push(current with { Next = current.Next + 1 });
            var child = _nodeResolver(current.Children[current.Next]);
            if (child != null && WriteStart(writer, child, out var grandchildren))
                open.Push(new OpenNode(grandchildren, child is XdmElement, 0));
        }
    }

    /// <summary>An element or document whose children are being written, and the next child.</summary>
    private readonly record struct OpenNode(IReadOnlyList<NodeId> Children, bool IsElement, int Next);

    /// <summary>
    /// Writes a text, comment or processing instruction node, or an element's start tag, namespace
    /// declarations and attributes. True, with the children, for an element or a document: its
    /// children follow, and an element's end tag after them.
    /// </summary>
    private bool WriteStart(XmlWriter writer, XdmNode node, out IReadOnlyList<NodeId> children)
    {
        switch (node)
        {
            case XdmElement element:
                WriteStartElement(writer, element);
                children = element.Children;
                return true;

            case XdmText text:
                writer.WriteString(text.Value);
                break;

            case XdmComment comment:
                writer.WriteComment(comment.Value);
                break;

            case XdmProcessingInstruction pi:
                writer.WriteProcessingInstruction(pi.Target, pi.Value);
                break;

            case XdmDocument document:
                children = document.Children;
                return true;
        }
        children = Array.Empty<NodeId>();
        return false;
    }

    /// <summary>
    /// A <see cref="StringWriter"/> that reports its encoding as UTF-8.
    /// </summary>
    /// <remarks>
    /// <para>
    /// When <see cref="XmlWriter"/> writes to a <see cref="StringWriter"/> (or
    /// <see cref="System.Text.StringBuilder"/>), it reads the declared encoding from
    /// <see cref="TextWriter.Encoding"/> — which is always UTF-16 for .NET strings,
    /// regardless of the <see cref="XmlWriterSettings.Encoding"/> property.  Overriding
    /// <see cref="Encoding"/> here makes the XML declaration say
    /// <c>encoding="utf-8"</c>, which is the correct declared encoding for content
    /// consumed as a .NET <see langword="string"/> and later saved / transmitted as UTF-8
    /// bytes.
    /// </para>
    /// </remarks>
    private sealed class Utf8StringWriter : StringWriter
    {
        public override Encoding Encoding => Encoding.UTF8;
    }

    private void WriteStartElement(XmlWriter writer, XdmElement element)
    {
        var namespaceUri = _namespaceResolver(element.Namespace) ?? string.Empty;
        var prefix = element.Prefix;

        // Always pass the element's namespace, even the empty one. The one-argument
        // WriteStartElement takes the AMBIENT default namespace, so an element in no namespace
        // under an ancestor's xmlns="urn:d" was opened in urn:d; writing its recorded xmlns=""
        // then contradicted that in the same start tag and XmlWriter threw "The prefix '' cannot
        // be redefined from 'urn:d' to ''" (phoenixmldb-core#6). Given "", XmlWriter emits the
        // undeclaration itself when one is needed and nothing when it is not.
        if (prefix != null)
            writer.WriteStartElement(prefix, element.LocalName, namespaceUri);
        else
            writer.WriteStartElement(element.LocalName, namespaceUri);

        // Write namespace declarations
        foreach (var nsDecl in element.NamespaceDeclarations)
        {
            var nsUri = _namespaceResolver(nsDecl.Namespace) ?? string.Empty;
            // The default namespace the element was just opened in is already declared.
            if (string.IsNullOrEmpty(nsDecl.Prefix) && prefix == null && nsUri == namespaceUri)
                continue;
            if (string.IsNullOrEmpty(nsDecl.Prefix))
                writer.WriteAttributeString("xmlns", nsUri);
            else
                writer.WriteAttributeString("xmlns", nsDecl.Prefix, null, nsUri);
        }

        // Write attributes
        foreach (var attrId in element.Attributes)
        {
            var attr = _nodeResolver(attrId) as XdmAttribute;
            if (attr != null)
            {
                var attrNsUri = _namespaceResolver(attr.Namespace) ?? string.Empty;

                if (attr.Prefix != null)
                    writer.WriteAttributeString(attr.Prefix, attr.LocalName, attrNsUri, attr.Value);
                else if (!string.IsNullOrEmpty(attrNsUri))
                    writer.WriteAttributeString(attr.LocalName, attrNsUri, attr.Value);
                else
                    writer.WriteAttributeString(attr.LocalName, attr.Value);
            }
        }
    }
}
