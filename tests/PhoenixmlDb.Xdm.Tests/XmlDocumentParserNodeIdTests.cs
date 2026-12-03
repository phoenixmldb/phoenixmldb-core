using PhoenixmlDb.Core;
using PhoenixmlDb.Xdm.Nodes;
using PhoenixmlDb.Xdm.Parsing;
using Xunit;

namespace PhoenixmlDb.Xdm.Tests;

/// <summary>
/// A caller can parse a text once to count its nodes, then again with ids that it allocated. The
/// first id must change only the ids, and the ids must fill the block that starts there.
/// </summary>
public sealed class XmlDocumentParserNodeIdTests
{
    // The document, a, x, the text t, the comment, b, y, z, the text u, a space and the processing
    // instruction. The space is kept in mixed content. A namespace declaration is not a node.
    private const string Mixed = "<a xmlns='urn:1' x='1'>t<!--c--><b y='2' z='3'>u</b> <?p d?></a>";

    // The document, a, b, c and the text v, and three whitespace nodes when whitespace is kept.
    private const string Indented = "<a>\n  <b/>\n  <c>v</c>\n</a>";

    [Theory]
    [InlineData(Mixed, false, 11)]
    [InlineData(Mixed, true, 11)]
    [InlineData(Indented, false, 5)]
    [InlineData(Indented, true, 8)]
    public void The_first_id_changes_only_the_ids(string xml, bool preserve, int count)
    {
        const ulong low = 1;
        const ulong high = 5_000_000_000; // more than 32 bits
        var first = Parse(xml, low, preserve);
        var second = Parse(xml, high, preserve);

        CheckIds(first, low, count);
        CheckIds(second, high, count);
        Assert.Equal(Nodes(first, low), Nodes(second, high));
        Assert.Equal(Links(first, low), Links(second, high));
    }

    // A new parser for each text: a parser that is used again also returns its earlier nodes.
    private static ParseResult Parse(string xml, ulong first, bool preserve) =>
        new XmlDocumentParser(
            new DocumentId(7),
            new NodeId(first),
            static uri => uri.Length == 0 ? NamespaceId.None : new NamespaceId(100),
            preserve).Parse(xml, "urn:doc");

    private static void CheckIds(ParseResult result, ulong first, int count)
    {
        Assert.Equal((uint)count, result.NodeCount);
        Assert.Equal(count, result.Nodes.Count);
        var block = Enumerable.Range(0, count).Select(i => first + (ulong)i);
        Assert.Equal(block, result.Nodes.Select(n => n.Id.Value).Order());
        Assert.Equal(first, result.Document.Id.Value);
        Assert.Same(result.Document, Assert.Single(result.Nodes, n => n.Id == result.Document.Id));
        Assert.Same(result.Document, Assert.Single(result.Nodes, n => n.Parent is null));
        Assert.All(result.Nodes, n => Assert.Equal(new DocumentId(7), n.Document));

        // Each node but the document is linked once, as an attribute or a child, from its parent.
        var parents = Nodes(result, first).Where(n => n.Parent is not null).Select(n => (n.Parent!.Value, n.Id));
        Assert.Equal(parents.Order(), Links(result, first).Order());
    }

    /// <summary>The nodes in their order, with ids as offsets from the first id.</summary>
    private static IEnumerable<(XdmNodeKind Kind, ulong Id, ulong? Parent)> Nodes(ParseResult result, ulong first) =>
        result.Nodes.Select(n => (n.NodeKind, n.Id.Value - first, n.Parent?.Value - first));

    /// <summary>Each link to an attribute or a child, in order, with ids as offsets from the first id.</summary>
    private static IEnumerable<(ulong Parent, ulong Linked)> Links(ParseResult result, ulong first) =>
        result.Nodes.SelectMany(n => LinkedIds(n).Select(id => (n.Id.Value - first, id.Value - first)));

    private static IEnumerable<NodeId> LinkedIds(XdmNode node) => node switch
    {
        XdmDocument document => document.Children,
        XdmElement element => element.Attributes.Concat(element.Children),
        _ => [],
    };
}
