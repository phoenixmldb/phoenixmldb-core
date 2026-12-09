using AwesomeAssertions;
using PhoenixmlDb.Core;
using PhoenixmlDb.Xdm.Nodes;
using PhoenixmlDb.Xdm.Parsing;
using Xunit;

namespace PhoenixmlDb.Xdm.Tests;

/// <summary>
/// Carriage returns and line feeds in text and attribute values: parse, serialize and parse
/// again must give the same value.
/// </summary>
public class XmlSerializerLineEndingTests
{
    private const string Declaration = "<?xml version=\"1.0\" encoding=\"utf-8\"?>";

    private readonly Dictionary<string, NamespaceId> _uriToId = new()
    {
        { "", NamespaceId.None },
        { "http://www.w3.org/XML/1998/namespace", NamespaceId.Xml },
        { "http://www.w3.org/2000/xmlns/", NamespaceId.Xmlns },
    };

    private readonly Dictionary<NamespaceId, string> _idToUri = new()
    {
        { NamespaceId.None, "" },
        { NamespaceId.Xml, "http://www.w3.org/XML/1998/namespace" },
        { NamespaceId.Xmlns, "http://www.w3.org/2000/xmlns/" },
    };

    private uint _nextNsId = NamespaceId.FirstUserNamespaceId;

    [Fact]
    public void Carriage_return_in_text_is_written_as_a_character_reference()
    {
        var output = Serialize("<r>a&#xD;b</r>", indent: false);

        output.Should().Be(Declaration + "<r>a&#xD;b</r>",
            because: "a carriage return in text is kept only as a character reference");
        TextOf(output).Should().Be("a\rb",
            because: "parsing the output again gives the carriage return back");
    }

    [Fact]
    public void Carriage_return_line_feed_in_text_keeps_both_characters()
    {
        var output = Serialize("<r>a&#xD;&#xA;b</r>", indent: false);

        output.Should().Be(Declaration + "<r>a&#xD;\nb</r>",
            because: "the carriage return is a character reference and the line feed stays a line feed");
        TextOf(output).Should().Be("a\r\nb",
            because: "parsing the output again gives both characters back");
    }

    [Fact]
    public void Carriage_return_in_indented_text_is_written_as_a_character_reference()
    {
        var output = Serialize("<r>a&#xD;b</r>", indent: true);

        output.Should().Contain("<r>a&#xD;b</r>",
            because: "indenting does not change the text of an element");
        output.Should().NotContain("\r",
            because: "the indent line ends stay line feeds");
        TextOf(output).Should().Be("a\rb",
            because: "parsing the indented output again gives the carriage return back");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Line_end_and_tab_characters_in_an_attribute_value_are_character_references(bool indent)
    {
        var output = Serialize("<r v=\"a&#xD;b&#xA;c&#x9;d\"/>", indent);

        output.Should().Contain("v=\"a&#xD;b&#xA;c&#x9;d\"",
            because: "attribute normalization would change these characters if they were written as text");
        AttributeOf(output).Should().Be("a\rb\nc\td",
            because: "parsing the output again gives the same attribute value");
    }

    private string Serialize(string xml, bool indent)
    {
        var (doc, store) = Parse(xml);
        var serializer = new XmlSerializer(
            id => store.TryGetValue(id, out var n) ? n : null,
            ns => _idToUri.TryGetValue(ns, out var uri) ? uri : null,
            indent);
        return serializer.Serialize(doc);
    }

    private string TextOf(string xml)
        => string.Concat(Parse(xml).Store.Values.OfType<XdmText>().Select(t => t.Value));

    private string AttributeOf(string xml)
        => Parse(xml).Store.Values.OfType<XdmAttribute>().Single().Value;

    private (XdmDocument Doc, Dictionary<NodeId, XdmNode> Store) Parse(string xml)
    {
        var parser = new XmlDocumentParser(new DocumentId(1), new NodeId(1), ResolveNamespace, preserveWhitespace: false);
        var result = parser.Parse(xml);
        return (result.Document, result.Nodes.ToDictionary(n => n.Id));
    }

    private NamespaceId ResolveNamespace(string uri)
    {
        if (_uriToId.TryGetValue(uri, out var id))
            return id;
        var newId = new NamespaceId(_nextNsId++);
        _uriToId[uri] = newId;
        _idToUri[newId] = uri;
        return newId;
    }
}
