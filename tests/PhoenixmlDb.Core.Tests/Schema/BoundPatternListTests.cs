using System.Collections;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Schema;
using AwesomeAssertions;
using PhoenixmlDb.Core.Schema;
using Xunit;

namespace PhoenixmlDb.Core.Tests.Schema;

/// <summary>
/// <see cref="SchemaPatternGuard.Bound"/> gives a compiled set's pattern facets a new match time
/// limit while other checks may be reading the set: the list of patterns a check already holds
/// stays as it was, and the set takes a new list with the bounded patterns.
/// </summary>
public sealed class BoundPatternListTests
{
    private const string Schema =
        "<xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\" targetNamespace=\"urn:l\"><xs:simpleType name=\"code\"><xs:restriction base=\"xs:string\"><xs:pattern value=\"[a-z]+\"/></xs:restriction></xs:simpleType></xs:schema>";

    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(50);

    private static XmlSchemaSet Compiled()
    {
        var set = new XmlSchemaSet { XmlResolver = null };
        using (var reader = XmlReader.Create(new StringReader(Schema)))
            set.Add("urn:l", reader);
        set.Compile();
        return set;
    }

    // The list System.Xml matches the type's values against, as the set holds it now.
    private static IList PatternsOf(XmlSchemaSet set)
    {
        const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var type = (XmlSchemaSimpleType)set.GlobalTypes[new XmlQualifiedName("code", "urn:l")]!;
        var facets = type.Datatype!.GetType().GetProperty("Restriction", any)!.GetValue(type.Datatype)!;
        return (IList)facets.GetType().GetField("Patterns", any)!.GetValue(facets)!;
    }

    [Fact]
    public void A_bound_leaves_the_pattern_list_a_reader_holds_as_it_is()
    {
        var set = Compiled();
        var held = PatternsOf(set);
        var pattern = (Regex)held[0]!;

        SchemaPatternGuard.Bound(set, Limit);

        held[0].Should().BeSameAs(pattern, "the list a reader holds is not changed");
        pattern.MatchTimeout.Should().Be(Regex.InfiniteMatchTimeout);
        var now = PatternsOf(set);
        now.Should().NotBeSameAs(held, "the set takes a new list in place of the one a reader holds");
        ((Regex)now[0]!).MatchTimeout.Should().Be(Limit);
        ((Regex)now[0]!).ToString().Should().Be(pattern.ToString());
    }

    [Fact]
    public void A_bound_to_the_same_limit_changes_nothing()
    {
        var set = Compiled();
        SchemaPatternGuard.Bound(set, Limit);
        var bounded = PatternsOf(set);

        SchemaPatternGuard.Bound(set, Limit);

        PatternsOf(set).Should().BeSameAs(bounded);
    }
}
