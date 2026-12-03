using System.Linq;
using System.Xml;
using AwesomeAssertions;
using PhoenixmlDb.Core.Xml;
using Xunit;

namespace PhoenixmlDb.Core.Tests.Xml;

public sealed class XPointerEvaluatorTests
{
    private static XmlDocument Doc(string xml)
    {
        var d = new XmlDocument { PreserveWhitespace = true };
        d.LoadXml(xml);
        return d;
    }

    [Fact]
    public void Shorthand_selects_element_by_xml_id()
    {
        var d = Doc("<r xmlns:xml='http://www.w3.org/XML/1998/namespace'>" +
                    "<a xml:id='p1'>one</a><b xml:id='p2'>two</b></r>");
        var nodes = XPointerEvaluator.Evaluate(d, "p2", 5000);
        nodes.Should().ContainSingle();
        nodes[0].Should().BeAssignableTo<XmlElement>();
        ((XmlElement)nodes[0]).InnerText.Should().Be("two");
    }

    [Fact]
    public void Shorthand_no_match_returns_empty()
    {
        var d = Doc("<r><a xml:id='p1'/></r>");
        XPointerEvaluator.Evaluate(d, "nope", 5000).Should().BeEmpty();
    }

    [Fact]
    public void Grammar_invalid_pointer_is_fatal()
    {
        var d = Doc("<r/>");
        // Unbalanced parens — not a shorthand (has '('), not a valid scheme part.
        var act = () => XPointerEvaluator.Evaluate(d, "element(/1", 5000);
        act.Should().Throw<XIncludeException>()
            .Which.Kind.Should().Be(XIncludeErrorKind.MalformedInclude);
    }

    [Fact]
    public void Unknown_scheme_part_is_skipped_not_fatal()
    {
        var d = Doc("<r><a xml:id='x'/></r>");
        // bogus() is unknown → skipped; whole pointer selects nothing → empty (NOT fatal).
        XPointerEvaluator.Evaluate(d, "bogus(whatever)", 5000).Should().BeEmpty();
    }

    [Fact]
    public void Element_root_relative_child_sequence()
    {
        var d = Doc("<r><a>one</a><b><c>deep</c></b></r>");
        // /1 = document element r; /1/2 = r's 2nd element child (b); /1/2/1 = b's 1st (c).
        var nodes = XPointerEvaluator.Evaluate(d, "element(/1/2/1)", 5000);
        nodes.Should().ContainSingle();
        ((XmlElement)nodes[0]).InnerText.Should().Be("deep");
    }

    [Fact]
    public void Element_id_rooted_child_sequence()
    {
        var d = Doc("<r><list xml:id='L'><i>a</i><i>b</i></list></r>");
        // element(L/2) = the xml:id='L' element's 2nd element child.
        var nodes = XPointerEvaluator.Evaluate(d, "element(L/2)", 5000);
        nodes.Should().ContainSingle();
        ((XmlElement)nodes[0]).InnerText.Should().Be("b");
    }

    [Fact]
    public void Element_index_past_children_is_empty()
    {
        var d = Doc("<r><a/></r>");
        XPointerEvaluator.Evaluate(d, "element(/1/5)", 5000).Should().BeEmpty();
    }

    // ── the data of an element() part ──

    /// <summary>
    /// The names of the nodes that the pointer selects, in order. These tests are not about time,
    /// so the limit for an xpath1() part is long.
    /// </summary>
    private static string Selected(XmlDocument d, string pointer)
        => string.Join(' ', XPointerEvaluator.Evaluate(d, pointer, 600_000).Select(n => n.Name));

    /// <summary>A document whose element <c>a</c> has exactly this xml:id, valid or not.</summary>
    private static XmlDocument WithId(string id)
    {
        var d = Doc("<a/>");
        var attribute = d.CreateAttribute("xml", "id", "http://www.w3.org/XML/1998/namespace");
        attribute.Value = id;
        d.DocumentElement!.SetAttributeNode(attribute);
        return d;
    }

    [Theory]
    [InlineData("r", "r")]
    [InlineData("r/1", "b1")]
    [InlineData("/1", "r")]
    [InlineData("/1/2", "b2")]
    [InlineData("/1/10", "b10")]
    [InlineData("r/10", "b10")]
    [InlineData("missing", "")]
    [InlineData("missing/1", "")]
    public void Element_data_that_is_valid_selects_what_it_names(string data, string expected)
    {
        var children = string.Concat(Enumerable.Range(1, 10).Select(n => $"<b{n}/>"));
        Assert.Equal(expected, Selected(Doc($"<r xml:id='r'>{children}</r>"), $"element({data})"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    [InlineData("//1")]
    [InlineData("/1/")]
    [InlineData("r/")]
    [InlineData("r//1")]
    [InlineData("/0")]
    [InlineData("/1/0")]
    [InlineData("/00")]
    [InlineData("/+1")]
    [InlineData("r/+1")]
    [InlineData("/-1")]
    [InlineData("/ 1")]
    [InlineData("/1 ")]
    [InlineData(" /1")]
    [InlineData("/1.0")]
    [InlineData("/1/x")]
    [InlineData("/1,0")]
    [InlineData("/١")]
    [InlineData("/１")]
    public void Element_data_with_a_child_sequence_that_is_not_valid_selects_nothing(string data)
    {
        Assert.Equal("", Selected(Doc("<r xml:id='r'><b/></r>"), $"element({data})"));
    }

    [Theory]
    [InlineData("/01")]
    [InlineData("r/01")]
    public void Element_child_numbers_have_no_leading_zero(string data)
    {
        Assert.Equal("", Selected(Doc("<r xml:id='r'><b/></r>"), $"element({data})"));
    }

    /// <summary>The number is valid, also where it is too large for an int, and no element has so many children.</summary>
    [Theory]
    [InlineData("2147483647")]
    [InlineData("2147483648")]
    [InlineData("4294967297")]
    [InlineData("18446744073709551617")]
    [InlineData("100000000000000000000000000000000000000001")]
    public void Element_child_numbers_can_be_too_large_to_select_anything(string number)
    {
        var d = Doc("<r xml:id='r'><b/></r>");
        Assert.Equal("", Selected(d, $"element(/{number})"));
        Assert.Equal("", Selected(d, $"element(r/{number})"));
        Assert.Equal("r", Selected(d, $"element(/{number}/1)element(r)"));
    }

    /// <summary>The document has an element with this xml:id, so only the check of the name refuses it.</summary>
    [Theory]
    [InlineData("1a")]
    [InlineData("-a")]
    [InlineData(".a")]
    [InlineData(":")]
    [InlineData("a:b")]
    [InlineData(" a")]
    [InlineData("a ")]
    [InlineData("a b")]
    [InlineData("a\tb")]
    [InlineData("a\nb")]
    [InlineData("a=b")]
    [InlineData("a[1]")]
    [InlineData("*")]
    public void Element_names_that_are_not_valid_select_nothing(string name)
    {
        Assert.Equal("", Selected(WithId(name), $"element({name})"));
        Assert.Equal("", Selected(WithId(name), $"element({name}/1)"));
    }

    /// <summary>
    /// The first and the last character of each range in a Name of XML 1.0 (Fifth Edition), and
    /// the characters beside them, as the first character of a name and as a later one.
    /// </summary>
    [Theory]
    [InlineData(0x2C, false, false)]
    [InlineData(0x2D, false, true)]
    [InlineData(0x2E, false, true)]
    [InlineData(0x30, false, true)]
    [InlineData(0x39, false, true)]
    [InlineData(0x3A, false, false)]
    [InlineData(0x40, false, false)]
    [InlineData(0x41, true, true)]
    [InlineData(0x5A, true, true)]
    [InlineData(0x5B, false, false)]
    [InlineData(0x5F, true, true)]
    [InlineData(0x60, false, false)]
    [InlineData(0x61, true, true)]
    [InlineData(0x7A, true, true)]
    [InlineData(0x7B, false, false)]
    [InlineData(0xB6, false, false)]
    [InlineData(0xB7, false, true)]
    [InlineData(0xB8, false, false)]
    [InlineData(0xBF, false, false)]
    [InlineData(0xC0, true, true)]
    [InlineData(0xD6, true, true)]
    [InlineData(0xD7, false, false)]
    [InlineData(0xD8, true, true)]
    [InlineData(0xF6, true, true)]
    [InlineData(0xF7, false, false)]
    [InlineData(0xF8, true, true)]
    [InlineData(0x2FF, true, true)]
    [InlineData(0x300, false, true)]
    [InlineData(0x36F, false, true)]
    [InlineData(0x370, true, true)]
    [InlineData(0x37D, true, true)]
    [InlineData(0x37E, false, false)]
    [InlineData(0x37F, true, true)]
    [InlineData(0x1FFF, true, true)]
    [InlineData(0x2000, false, false)]
    [InlineData(0x200B, false, false)]
    [InlineData(0x200C, true, true)]
    [InlineData(0x200D, true, true)]
    [InlineData(0x200E, false, false)]
    [InlineData(0x203E, false, false)]
    [InlineData(0x203F, false, true)]
    [InlineData(0x2040, false, true)]
    [InlineData(0x2041, false, false)]
    [InlineData(0x206F, false, false)]
    [InlineData(0x2070, true, true)]
    [InlineData(0x218F, true, true)]
    [InlineData(0x2190, false, false)]
    [InlineData(0x2BFF, false, false)]
    [InlineData(0x2C00, true, true)]
    [InlineData(0x2FEF, true, true)]
    [InlineData(0x2FF0, false, false)]
    [InlineData(0x3000, false, false)]
    [InlineData(0x3001, true, true)]
    [InlineData(0xD7FF, true, true)]
    [InlineData(0xE000, false, false)]
    [InlineData(0xF8FF, false, false)]
    [InlineData(0xF900, true, true)]
    [InlineData(0xFDCF, true, true)]
    [InlineData(0xFDD0, false, false)]
    [InlineData(0xFDEF, false, false)]
    [InlineData(0xFDF0, true, true)]
    [InlineData(0xFFFD, true, true)]
    [InlineData(0xFFFE, false, false)]
    [InlineData(0xFFFF, false, false)]
    [InlineData(0x10000, true, true)]
    [InlineData(0xEFFFF, true, true)]
    [InlineData(0xF0000, false, false)]
    [InlineData(0x10FFFF, false, false)]
    public void Element_names_have_the_characters_of_an_NCName(int codePoint, bool first, bool later)
    {
        var character = char.ConvertFromUtf32(codePoint);
        Assert.Equal(first ? "a" : "", Selected(WithId(character + "x"), $"element({character}x)"));
        Assert.Equal(later ? "a" : "", Selected(WithId("x" + character), $"element(x{character})"));
    }

    /// <summary>It is not a character, and it is not taken for U+FFFD, which a name can have.</summary>
    [Fact]
    public void Half_of_a_surrogate_pair_in_an_element_name_selects_nothing()
    {
        // Not InlineData: the text of an attribute argument cannot have half of a pair.
        string[] names = ["\ud800", "x\ud800", "\ud800x", "x\udc00", "\udc00\ud800"];
        foreach (var name in names)
        {
            Assert.Equal("", Selected(WithId(name), $"element({name})"));
            Assert.Equal("", Selected(WithId("�"), $"element({name})"));
            Assert.Equal("", Selected(WithId("x�"), $"element({name})"));
        }
    }

    /// <summary>With balanced quotes, the rest of the text would be a condition of its own in a search.</summary>
    [Theory]
    [InlineData("x' or 'a'='a")]
    [InlineData("x' or 'a'='b")]
    public void Balanced_quotes_in_an_element_name_select_nothing(string name)
    {
        Assert.Equal("", Selected(WithId("y"), $"element({name})"));
    }

    [Theory]
    [InlineData("'")]
    [InlineData("a'b")]
    [InlineData("a'b/1")]
    [InlineData("\"")]
    [InlineData("a\"b")]
    [InlineData("a^(b")]
    [InlineData("a(b)")]
    public void Other_text_that_is_not_an_element_name_selects_nothing(string data)
    {
        Assert.Equal("", Selected(WithId("a"), $"element({data})"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/0")]
    [InlineData("/1/x")]
    [InlineData("a'b")]
    [InlineData("x' or 'a'='b")]
    public void After_element_data_that_is_not_valid_the_next_part_is_tried(string data)
    {
        var d = Doc("<r xml:id='r'><b/></r>");
        Assert.Equal("b", Selected(d, $"element({data})element(r/1)"));
        Assert.Equal("b", Selected(d, $"element({data}) xpath1(/r/b)"));
    }

    [Fact]
    public void The_next_part_is_used_where_an_element_part_is_not_valid()
    {
        Assert.Equal("r", Selected(Doc("<r/>"), "element(/0)element(/1)"));
    }

    [Fact]
    public void Xpath1_selects_nodes()
    {
        var d = Doc("<r><x>1</x><x>2</x></r>");
        var nodes = XPointerEvaluator.Evaluate(d, "xpath1(//x)", 5000);
        nodes.Should().HaveCount(2);
        nodes.Select(nd => nd.InnerText).Should().Equal("1", "2");
    }

    [Fact]
    public void Xmlns_then_xpath1_binds_prefix()
    {
        var d = Doc("<r xmlns:foo='urn:foo'><foo:e>hit</foo:e><e>miss</e></r>");
        var nodes = XPointerEvaluator.Evaluate(d, "xmlns(p=urn:foo)xpath1(//p:e)", 5000);
        nodes.Should().ContainSingle();
        nodes[0].InnerText.Should().Be("hit");
    }

    private const string XmlnsDoc =
        "<r xmlns:foo='urn:foo' xmlns:bar='urn:bar'><foo:e>foo</foo:e><bar:e>bar</bar:e><e>none</e></r>";

    // xmlns() scheme: NCName S? '=' S? EscapedNamespaceName. A part that is not valid, or that
    // binds xml, xmlns or their namespaces, is ignored and changes nothing.
    [Theory]
    [InlineData("xmlns(p = urn:foo)xpath1(//p:e)", "foo")]
    [InlineData("xmlns(p\t=\r\n urn:foo)xpath1(//p:e)", "foo")]
    [InlineData("xmlns(p=urn:bar)xmlns(p=urn:foo)xpath1(//p:e)", "foo")]
    [InlineData("xmlns(p=urn:foo )xpath1(//p:e)", "")]
    [InlineData("xmlns(=urn:foo)xpath1(//e)", "none")]
    [InlineData("xmlns(urn:foo)xpath1(//e)", "none")]
    [InlineData("xmlns(p:q=urn:foo)xpath1(//e)", "none")]
    [InlineData("xmlns(1p=urn:foo)xpath1(//e)", "none")]
    [InlineData("xmlns(xml=urn:foo)xpath1(//e)", "none")]
    [InlineData("xmlns(xmlns=urn:foo)xpath1(//e)", "none")]
    [InlineData("xmlns(p=http://www.w3.org/XML/1998/namespace)xpath1(//e)", "none")]
    [InlineData("xmlns(p=http://www.w3.org/2000/xmlns/)xpath1(//e)", "none")]
    [InlineData("xmlns(p=urn:foo)xmlns( p=urn:bar)xpath1(//p:e)", "foo")]
    [InlineData("xmlns(p=urn:foo)xmlns(p=http://www.w3.org/2000/xmlns/)xpath1(//p:e)", "foo")]
    [InlineData("xmlns(p=urn:foo)xmlns(p=http://www.w3.org/XML/1998/namespace)xpath1(//p:e)", "foo")]
    public void Xmlns_parts_follow_the_scheme_and_others_are_ignored(string text, string expected)
    {
        var nodes = XPointerEvaluator.Evaluate(Doc(XmlnsDoc), text, 5000);
        string.Concat(nodes.Select(n => n.InnerText)).Should().Be(expected);
    }

    [Fact]
    public void An_xmlns_part_with_space_before_its_prefix_binds_nothing()
    {
        // The part is ignored, so p is not bound, and the xpath1() expression is not valid.
        var act = () => XPointerEvaluator.Evaluate(Doc(XmlnsDoc), "xmlns( p=urn:foo)xpath1(//p:e)", 5000);
        act.Should().Throw<XIncludeException>()
            .Which.Kind.Should().Be(XIncludeErrorKind.MalformedInclude);
    }

    [Fact]
    public void An_xmlns_part_can_bind_a_prefix_to_no_namespace()
    {
        // From the code, not yet proved by a run: p is bound to the empty name, and //p:e then
        // selects the element that has no namespace.
        var nodes = XPointerEvaluator.Evaluate(Doc(XmlnsDoc), "xmlns(p=)xpath1(//p:e)", 5000);
        string.Concat(nodes.Select(n => n.InnerText)).Should().Be("none");
    }

    [Fact]
    public void Multi_part_first_empty_second_wins()
    {
        var d = Doc("<r><a xml:id='real'>found</a></r>");
        // element(/1/9) selects nothing → fall through to element(real).
        var nodes = XPointerEvaluator.Evaluate(d, "element(/1/9)element(real)", 5000);
        nodes.Should().ContainSingle();
        nodes[0].InnerText.Should().Be("found");
    }

    [Fact]
    public void Xpath1_invalid_expression_is_fatal()
    {
        var d = Doc("<r/>");
        var act = () => XPointerEvaluator.Evaluate(d, "xpath1(this is not xpath)", 5000);
        act.Should().Throw<XIncludeException>()
            .Which.Kind.Should().Be(XIncludeErrorKind.MalformedInclude);
    }

    /// <summary>
    /// End-to-end check that <c>xpathTimeoutMs</c> reaches the evaluation and that exceeding it
    /// surfaces as <see cref="XIncludeErrorKind.LimitExceeded"/> — i.e. a pathological xpath1()
    /// in an XInclude cannot hang the processor.
    ///
    /// This asserts a WALL-CLOCK THRESHOLD, which is the weakest kind of assertion, so the
    /// margin is deliberately enormous rather than merely sufficient. At 4000 iterations it was
    /// ~20-40 ms against a 1 ms budget — a ~20x margin — and that was NOT enough: on 2026-08-23
    /// the identical commit passed on the main-branch run and failed on the tag run, on net10
    /// only, with the evaluation apparently completing inside 1 ms. That behaviour was never
    /// explained; a 20x margin simply is not a guarantee.
    ///
    /// Since the cause is unexplained, the margin is not "tuned" — it is raised to ~300x, and
    /// the ACTUAL guarantee lives in RunOnLargeStackTests, which proves the same timeout with a
    /// blocking work item and no timing race at all. If this test ever flakes again, delete it:
    /// the deterministic one already covers the mechanism, and this only adds the pass-through.
    /// </summary>
    [Fact]
    public void Xpath1_over_time_budget_throws_LimitExceeded()
    {
        var sb = new System.Text.StringBuilder("<r>");
        for (int i = 0; i < 40_000; i++) sb.Append("<a><b><c/></b></a>");
        sb.Append("</r>");
        var d = Doc(sb.ToString());
        var act = () => XPointerEvaluator.Evaluate(d, "xpath1(//a//b//c[.//*])", xpathTimeoutMs: 1);
        act.Should().Throw<XIncludeException>().Which.Kind.Should().Be(XIncludeErrorKind.LimitExceeded);
    }

    [Fact]
    public void Xpath1_within_budget_succeeds()
    {
        var d = Doc("<r><x>1</x><x>2</x></r>");
        var nodes = XPointerEvaluator.Evaluate(d, "xpath1(//x)", xpathTimeoutMs: 600_000);
        nodes.Should().HaveCount(2);
    }
}
