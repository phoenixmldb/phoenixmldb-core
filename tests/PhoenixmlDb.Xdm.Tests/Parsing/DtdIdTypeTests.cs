using System.Text;
using AwesomeAssertions;
using PhoenixmlDb.Core;
using PhoenixmlDb.Xdm.Nodes;
using PhoenixmlDb.Xdm.Parsing;
using PhoenixmlDb.Xdm.Serialization;
using Xunit;

namespace PhoenixmlDb.Xdm.Tests.Parsing;

/// <summary>
/// <see cref="XmlDocumentParser"/> marks an attribute that a DTD declares <c>ID</c> with
/// <see cref="XdmAttribute.IsId"/>, and one declared <c>IDREF</c> or <c>IDREFS</c> with
/// <see cref="XdmAttribute.IsIdRef"/>, whether or not the DTD also declares the element
/// (XML 1.0 section 3.3: an attribute-list declaration gives the type on its own).
/// </summary>
public sealed class DtdIdTypeTests
{
    private const string AttlistOnly = """
        <!DOCTYPE r [
          <!ATTLIST e k ID #IMPLIED ref IDREF #IMPLIED refs IDREFS #IMPLIED plain CDATA #IMPLIED>
        ]>
        <r><e k="a" ref="a" refs="a a" plain="a"/></r>
        """;

    private const string WithElementDeclarations = """
        <!DOCTYPE r [
          <!ELEMENT r (e*)>
          <!ELEMENT e EMPTY>
          <!ATTLIST e k ID #IMPLIED ref IDREF #IMPLIED refs IDREFS #IMPLIED plain CDATA #IMPLIED>
        ]>
        <r><e k="a" ref="a" refs="a a" plain="a"/></r>
        """;

    [Theory]
    [InlineData("String")]
    [InlineData("TextReader")]
    [InlineData("TextReaderStripping")]
    [InlineData("Stream")]
    [InlineData("StreamStripping")]
    public void An_attlist_only_dtd_gives_ID_IDREF_and_IDREFS_attributes_their_flags(string entry)
    {
        var result = Parse(AttlistOnly, entry);

        AssertFlags(result);
    }

    [Theory]
    [InlineData("String")]
    [InlineData("TextReader")]
    [InlineData("TextReaderStripping")]
    [InlineData("Stream")]
    [InlineData("StreamStripping")]
    public void A_dtd_with_element_declarations_gives_ID_IDREF_and_IDREFS_attributes_their_flags(string entry)
    {
        var result = Parse(WithElementDeclarations, entry);

        AssertFlags(result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_prefixed_element_and_attribute_get_their_flags_from_the_dtd(bool declareElements)
    {
        var elementDecls = declareElements ? "<!ELEMENT r (p:e*)> <!ELEMENT p:e EMPTY>" : "";
        var xml = $"""
            <!DOCTYPE r [
              {elementDecls}
              <!ATTLIST p:e p:k ID #IMPLIED p:ref IDREF #IMPLIED k CDATA #IMPLIED>
            ]>
            <r xmlns:p="urn:p"><p:e p:k="a" p:ref="a" k="b"/></r>
            """;

        var result = Parse(xml, "String");

        var attrs = result.Nodes.OfType<XdmAttribute>().ToList();
        var k = attrs.Single(a => a.LocalName == "k" && a.Prefix == "p");
        var r = attrs.Single(a => a.LocalName == "ref");
        var plainK = attrs.Single(a => a.LocalName == "k" && a.Prefix is null);
        k.IsId.Should().BeTrue();
        k.IsIdRef.Should().BeFalse();
        r.IsIdRef.Should().BeTrue();
        r.IsId.Should().BeFalse();
        plainK.IsId.Should().BeFalse();
        plainK.IsIdRef.Should().BeFalse();
    }

    [Fact]
    public void An_attribute_list_applies_only_to_the_element_it_names()
    {
        const string xml = """
            <!DOCTYPE r [ <!ATTLIST e k ID #IMPLIED> ]>
            <r><e k="a"/><f k="b"/></r>
            """;

        var result = Parse(xml, "String");

        var byValue = result.Nodes.OfType<XdmAttribute>().ToDictionary(a => a.Value);
        byValue["a"].IsId.Should().BeTrue();
        byValue["b"].IsId.Should().BeFalse();
    }

    [Fact]
    public void An_IDREF_attribute_with_a_dtd_default_value_is_an_IDREF()
    {
        const string xml = """
            <!DOCTYPE r [ <!ATTLIST e k ID #IMPLIED ref IDREF "a"> ]>
            <r><e k="a"/></r>
            """;

        var result = Parse(xml, "String");

        var r = result.Nodes.OfType<XdmAttribute>().Single(a => a.LocalName == "ref");
        r.Value.Should().Be("a");
        r.IsIdRef.Should().BeTrue();
    }

    [Fact]
    public void Without_a_dtd_an_attribute_named_id_is_not_an_ID()
    {
        var result = Parse("<r><e id='a' ref='a'/></r>", "String");

        result.Nodes.OfType<XdmAttribute>().Should().OnlyContain(a => !a.IsId && !a.IsIdRef);
    }

    [Fact]
    public void Attlist_only_flags_are_kept_through_the_serializer()
    {
        var result = Parse(AttlistOnly, "String");

        var read = result.Nodes.OfType<XdmAttribute>()
            .Select(a =>
            {
                var buffer = new byte[NodeSerializer.EstimateSize(a)];
                var written = NodeSerializer.Serialize(a, buffer);
                return (XdmAttribute)NodeReader.WithoutStringValueResolver(buffer.AsSpan(0, written)).Read(a.Id, a.Document);
            })
            .ToDictionary(a => a.LocalName);

        read["k"].IsId.Should().BeTrue();
        read["ref"].IsIdRef.Should().BeTrue();
        read["refs"].IsIdRef.Should().BeTrue();
        read["plain"].IsId.Should().BeFalse();
        read["plain"].IsIdRef.Should().BeFalse();
    }

    private static void AssertFlags(ParseResult result)
    {
        var attrs = result.Nodes.OfType<XdmAttribute>().ToDictionary(a => a.LocalName);
        attrs["k"].IsId.Should().BeTrue();
        attrs["k"].IsIdRef.Should().BeFalse();
        attrs["ref"].IsId.Should().BeFalse();
        attrs["ref"].IsIdRef.Should().BeTrue();
        attrs["refs"].IsId.Should().BeFalse();
        attrs["refs"].IsIdRef.Should().BeTrue();
        attrs["plain"].IsId.Should().BeFalse();
        attrs["plain"].IsIdRef.Should().BeFalse();
    }

    private static ParseResult Parse(string xml, string entry)
    {
        var stripping = entry is "TextReaderStripping" or "StreamStripping";
        var parser = new XmlDocumentParser(new DocumentId(1), new NodeId(1), Resolve, preserveWhitespace: !stripping);
        return entry switch
        {
            "String" => parser.Parse(xml),
            "TextReader" or "TextReaderStripping" => parser.Parse(new StringReader(xml)),
            "Stream" or "StreamStripping" => parser.Parse(new MemoryStream(Encoding.UTF8.GetBytes(xml))),
            _ => throw new ArgumentOutOfRangeException(nameof(entry), entry, null),
        };
    }

    private static readonly Dictionary<string, NamespaceId> Namespaces = new()
    {
        { "", NamespaceId.None },
        { "http://www.w3.org/XML/1998/namespace", NamespaceId.Xml },
    };

    private static NamespaceId Resolve(string uri)
    {
        lock (Namespaces)
        {
            if (!Namespaces.TryGetValue(uri, out var id))
            {
                id = new NamespaceId(NamespaceId.FirstUserNamespaceId + (uint)Namespaces.Count);
                Namespaces[uri] = id;
            }
            return id;
        }
    }
}
