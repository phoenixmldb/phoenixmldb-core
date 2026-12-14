using System.Collections.Immutable;
using System.Xml;
using System.Xml.Schema;
using AwesomeAssertions;
using PhoenixmlDb.Core;
using PhoenixmlDb.Xdm.Nodes;
using PhoenixmlDb.Xdm.Parsing;
using PhoenixmlDb.Xdm.Serialization;
using Xunit;

namespace PhoenixmlDb.Xdm.Tests;

/// <summary>
/// The ID flags (<see cref="XdmAttribute.IsId"/>, <see cref="XdmAttribute.IsIdRef"/> and
/// <see cref="XdmElement.IsIdContent"/>) survive <see cref="NodeSerializer"/> and
/// <see cref="NodeReader"/>. They use free bits of the flags byte, so a record
/// written by Core 2.8.1 or earlier reads with the flags false.
/// </summary>
public class NodeIdFlagsSerializationTests
{
    private static readonly DocumentId DocId = new(7);
    private static readonly NodeId NodeIdValue = new(42);
    private static readonly NodeId ParentId = new(41);

    #region Bit layout

    [Theory]
    [InlineData("AttributeIsId", 0x04)]
    [InlineData("AttributeIsIdRef", 0x08)]
    [InlineData("ElementIsIdContent", 0x08)]
    public void Per_kind_id_flags_have_pinned_bit_values(string name, int value)
    {
        // By name, so the pin is on what consumers see.
        ((byte)Enum.Parse<NodeFlags>(name)).Should().Be((byte)value);
    }

    [Theory]
    [InlineData("None", 0x00)]
    [InlineData("HasParent", 0x01)]
    [InlineData("HasNamespace", 0x02)]
    [InlineData("HasChildren", 0x04)]
    [InlineData("InlineChildren", 0x08)]
    [InlineData("HasAttributes", 0x10)]
    [InlineData("HasNamespaceDecls", 0x20)]
    [InlineData("HasPrefix", 0x40)]
    [InlineData("Compressed", 0x80)]
    public void Existing_flags_keep_their_bit_values(string name, int value)
    {
        ((byte)Enum.Parse<NodeFlags>(name)).Should().Be((byte)value);
    }

    [Theory]
    [InlineData(true, false, 0x04)]
    [InlineData(false, true, 0x08)]
    [InlineData(true, true, 0x0C)]
    public void An_attribute_record_carries_the_id_flags_in_bits_2_and_3(bool isId, bool isIdRef, int idBits)
    {
        var attr = Attribute(isId, isIdRef, full: true);
        var buffer = new byte[256];

        NodeSerializer.Serialize(attr, buffer);

        buffer[0].Should().Be((byte)XdmNodeKind.Attribute);
        // 0x43 = HasParent | HasNamespace | HasPrefix, as 2.8.1 writes them.
        buffer[1].Should().Be((byte)(0x43 | idBits));
    }

    [Fact]
    public void An_element_record_carries_IsIdContent_in_bit_3_and_leaves_bit_7_clear()
    {
        var elem = Element(isIdContent: true);
        var buffer = new byte[256];

        NodeSerializer.Serialize(elem, buffer);

        buffer[0].Should().Be((byte)XdmNodeKind.Element);
        // 0x77 = every bit 2.8.1 writes for this element; 0x08 = IsIdContent.
        buffer[1].Should().Be(0x7F);
    }

    [Fact]
    public void A_record_without_id_flags_is_byte_identical_to_the_2_8_1_layout()
    {
        var attrBuffer = new byte[256];
        var attrLength = NodeSerializer.Serialize(Attribute(false, false, full: true), attrBuffer);
        attrBuffer.AsSpan(0, attrLength).ToArray().Should().Equal(OldLayoutAttribute());

        var elemBuffer = new byte[256];
        var elemLength = NodeSerializer.Serialize(Element(isIdContent: false), elemBuffer);
        elemBuffer.AsSpan(0, elemLength).ToArray().Should().Equal(OldLayoutElement());
    }

    [Fact]
    public void A_record_with_id_flags_has_the_same_length_as_one_without()
    {
        var withFlags = new byte[256];
        var without = new byte[256];

        NodeSerializer.Serialize(Attribute(true, true, full: true), withFlags)
            .Should().Be(NodeSerializer.Serialize(Attribute(false, false, full: true), without));
        withFlags.AsSpan(2).SequenceEqual(without.AsSpan(2)).Should().BeTrue();
        withFlags[1].Should().NotBe(without[1]);
    }

    #endregion

    #region Round trips

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    public void An_attribute_round_trip_keeps_IsId_and_IsIdRef(bool isId, bool isIdRef, bool full)
    {
        var attr = Attribute(isId, isIdRef, full);

        var result = RoundTrip(attr).Should().BeOfType<XdmAttribute>().Subject;

        result.IsId.Should().Be(isId);
        result.IsIdRef.Should().Be(isIdRef);
        result.Id.Should().Be(attr.Id);
        result.Document.Should().Be(attr.Document);
        result.Namespace.Should().Be(attr.Namespace);
        result.LocalName.Should().Be(attr.LocalName);
        result.Prefix.Should().Be(attr.Prefix);
        result.Parent.Should().Be(attr.Parent);
        result.Value.Should().Be(attr.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_element_round_trip_keeps_IsIdContent(bool isIdContent)
    {
        var elem = Element(isIdContent);

        var result = RoundTrip(elem).Should().BeOfType<XdmElement>().Subject;

        result.IsIdContent.Should().Be(isIdContent);
        result.Id.Should().Be(elem.Id);
        result.Document.Should().Be(elem.Document);
        result.Namespace.Should().Be(elem.Namespace);
        result.LocalName.Should().Be(elem.LocalName);
        result.Prefix.Should().Be(elem.Prefix);
        result.Parent.Should().Be(elem.Parent);
        result.Attributes.Should().Equal(elem.Attributes);
        result.Children.Should().Equal(elem.Children);
        result.NamespaceDeclarations.Should().Equal(elem.NamespaceDeclarations);
    }

    #endregion

    #region Records in the 2.8.1 layout

    [Fact]
    public void An_attribute_record_in_the_2_8_1_layout_reads_with_the_id_flags_false()
    {
        var reader = NodeReader.WithoutStringValueResolver(OldLayoutAttribute());

        var result = reader.Read(NodeIdValue, DocId).Should().BeOfType<XdmAttribute>().Subject;

        result.IsId.Should().BeFalse();
        result.IsIdRef.Should().BeFalse();
        result.Namespace.Should().Be(new NamespaceId(300));
        result.LocalName.Should().Be("k");
        result.Prefix.Should().Be("p");
        result.Parent.Should().Be(ParentId);
        result.Value.Should().Be("v1");
        reader.Position.Should().Be(OldLayoutAttribute().Length);
    }

    [Fact]
    public void An_element_record_in_the_2_8_1_layout_reads_with_IsIdContent_false()
    {
        var reader = NodeReader.WithoutStringValueResolver(OldLayoutElement());

        var result = reader.Read(NodeIdValue, DocId).Should().BeOfType<XdmElement>().Subject;

        result.IsIdContent.Should().BeFalse();
        result.Namespace.Should().Be(new NamespaceId(300));
        result.LocalName.Should().Be("e");
        result.Prefix.Should().Be("p");
        result.Parent.Should().Be(ParentId);
        result.Attributes.Should().Equal(new NodeId(43), new NodeId(44));
        result.NamespaceDeclarations.Should().Equal(new NamespaceBinding("p", new NamespaceId(300)));
        result.Children.Should().Equal(new NodeId(200));
        reader.Position.Should().Be(OldLayoutElement().Length);
    }

    #endregion

    #region Parser, then serializer

    [Fact]
    public void An_xml_id_attribute_keeps_IsId_through_the_serializer()
    {
        var attr = ParsedAttribute(Parse("<r><e xml:id='a'/></r>"), "id");

        attr.IsId.Should().BeTrue();
        ((XdmAttribute)RoundTrip(attr)).IsId.Should().BeTrue();
    }

    [Fact]
    public void Dtd_ID_and_IDREF_attributes_keep_their_flags_through_the_serializer()
    {
        const string xml = """
            <!DOCTYPE r [
              <!ELEMENT r (e*)>
              <!ELEMENT e EMPTY>
              <!ATTLIST e k ID #IMPLIED ref IDREF #IMPLIED refs IDREFS #IMPLIED>
            ]>
            <r><e k="a" ref="a" refs="a a"/></r>
            """;
        var result = Parse(xml);

        var k = (XdmAttribute)RoundTrip(ParsedAttribute(result, "k"));
        var r = (XdmAttribute)RoundTrip(ParsedAttribute(result, "ref"));
        var rs = (XdmAttribute)RoundTrip(ParsedAttribute(result, "refs"));

        k.IsId.Should().BeTrue();
        k.IsIdRef.Should().BeFalse();
        r.IsId.Should().BeFalse();
        r.IsIdRef.Should().BeTrue();
        rs.IsIdRef.Should().BeTrue();
    }

    [Fact]
    public void Xsd_ID_and_IDREF_flags_keep_their_values_through_the_serializer()
    {
        const string xsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
              <xs:element name="r">
                <xs:complexType>
                  <xs:sequence>
                    <xs:element name="code" type="xs:ID"/>
                    <xs:element name="e">
                      <xs:complexType>
                        <xs:attribute name="k" type="xs:ID"/>
                        <xs:attribute name="ref" type="xs:IDREF"/>
                      </xs:complexType>
                    </xs:element>
                  </xs:sequence>
                </xs:complexType>
              </xs:element>
            </xs:schema>
            """;
        var schemas = new XmlSchemaSet();
        using (var xsdReader = XmlReader.Create(new StringReader(xsd)))
            schemas.Add(null, xsdReader);
        schemas.Compile();

        var parser = new XmlDocumentParser(DocId, new NodeId(1), Resolve, preserveWhitespace: true);
        var result = parser.Parse(new StringReader("<r><code>c1</code><e k='a' ref='c1'/></r>"), null, schemas);

        var code = result.Nodes.OfType<XdmElement>().Single(e => e.LocalName == "code");
        code.IsIdContent.Should().BeTrue();
        ((XdmElement)RoundTrip(code)).IsIdContent.Should().BeTrue();

        var k = ParsedAttribute(result, "k");
        k.IsId.Should().BeTrue();
        ((XdmAttribute)RoundTrip(k)).IsId.Should().BeTrue();

        var r = ParsedAttribute(result, "ref");
        r.IsIdRef.Should().BeTrue();
        ((XdmAttribute)RoundTrip(r)).IsIdRef.Should().BeTrue();
    }

    #endregion

    #region Helpers

    private static XdmAttribute Attribute(bool isId, bool isIdRef, bool full) => new()
    {
        Id = NodeIdValue,
        Document = DocId,
        Namespace = full ? new NamespaceId(300) : NamespaceId.None,
        LocalName = "k",
        Prefix = full ? "p" : null,
        Parent = full ? ParentId : null,
        Value = "v1",
        IsId = isId,
        IsIdRef = isIdRef
    };

    private static XdmElement Element(bool isIdContent) => new()
    {
        Id = NodeIdValue,
        Document = DocId,
        Namespace = new NamespaceId(300),
        LocalName = "e",
        Prefix = "p",
        Parent = ParentId,
        Attributes = ImmutableArray.Create(new NodeId(43), new NodeId(44)),
        NamespaceDeclarations = ImmutableArray.Create(new NamespaceBinding("p", new NamespaceId(300))),
        Children = ImmutableArray.Create(new NodeId(200)),
        IsIdContent = isIdContent
    };

    /// <summary>The bytes Core 2.8.1 writes for <c>Attribute(false, false, full: true)</c>.</summary>
    private static byte[] OldLayoutAttribute() =>
    [
        (byte)XdmNodeKind.Attribute,
        0x43,             // HasParent | HasNamespace | HasPrefix
        0xAC, 0x02,       // namespace 300 (varint)
        0x01, (byte)'k',  // local name
        0x01, (byte)'p',  // prefix
        41,               // parent (varlong)
        0x02, (byte)'v', (byte)'1' // value
    ];

    /// <summary>The bytes Core 2.8.1 writes for <c>Element(isIdContent: false)</c>.</summary>
    private static byte[] OldLayoutElement() =>
    [
        (byte)XdmNodeKind.Element,
        0x77,             // HasParent | HasNamespace | HasChildren | HasAttributes | HasNamespaceDecls | HasPrefix
        0xAC, 0x02,       // namespace 300
        0x01, (byte)'e',  // local name
        0x01, (byte)'p',  // prefix
        41,               // parent
        0x02, 43, 44,     // attributes
        0x01, 0x01, (byte)'p', 0xAC, 0x02, // namespace declarations: p -> 300
        0x01, 0xC8, 0x01  // children: 200
    ];

    private static XdmNode RoundTrip(XdmNode node)
    {
        var buffer = new byte[NodeSerializer.EstimateSize(node)];
        var written = NodeSerializer.Serialize(node, buffer);
        return NodeReader.WithoutStringValueResolver(buffer.AsSpan(0, written)).Read(node.Id, node.Document);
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

    private static ParseResult Parse(string xml) =>
        new XmlDocumentParser(DocId, new NodeId(1), Resolve, preserveWhitespace: true).Parse(xml);

    private static XdmAttribute ParsedAttribute(ParseResult result, string localName) =>
        result.Nodes.OfType<XdmAttribute>().Single(a => a.LocalName == localName);

    #endregion
}
