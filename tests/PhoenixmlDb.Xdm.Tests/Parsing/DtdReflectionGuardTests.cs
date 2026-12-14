using System.Diagnostics;
using System.Xml;
using AwesomeAssertions;
using PhoenixmlDb.Xdm.Parsing;
using Xunit;

namespace PhoenixmlDb.Xdm.Tests.Parsing;

/// <summary>
/// The guard for the System.Xml internal members that <see cref="XmlDocumentParser"/> reads DTD
/// attribute types through (<see cref="DtdAttributeTypes"/>). It runs on every target framework,
/// so a .NET version that removes or changes one of them fails here, with the member's name.
/// </summary>
public sealed class DtdReflectionGuardTests
{
    [Fact]
    public void Dtd_reflection_guard_System_Xml_internal_members_have_the_expected_shape()
    {
        var types = DtdAttributeTypes.Default;

        if (types.Problem is not null || !types.IsAvailable)
            Assert.Fail(types.Message);
    }

    [Fact]
    public void A_missing_member_is_named_in_the_message()
    {
        var types = DtdAttributeTypes.Resolve(dtdInfoProperty: "NoSuchDtdInfo", readerSchemaTypeProperty: "NoSuchSchemaType");

        types.IsAvailable.Should().BeFalse();
        types.Problem.Should().Contain("XmlReader.NoSuchDtdInfo").And.Contain("XmlValidatingReaderImpl.NoSuchSchemaType");
        types.Message.Should().StartWith(DtdAttributeTypes.GuardName + ": ").And.Contain(types.Problem!);
    }

    [Fact]
    public void A_missing_member_gives_no_dtd_and_is_logged_once()
    {
        var types = DtdAttributeTypes.Resolve(dtdInfoProperty: "NoSuchDtdInfo");
        using var listener = new CollectingListener();
        Trace.Listeners.Add(listener);
        try
        {
            using var first = DtdReader();
            using var second = DtdReader();

            types.GetDtdInfo(first).Should().BeNull();
            types.GetDtdInfo(second).Should().BeNull();
        }
        finally
        {
            Trace.Listeners.Remove(listener);
        }

        listener.Lines.Where(l => l.Contains(DtdAttributeTypes.GuardName, StringComparison.Ordinal))
            .Should().ContainSingle().Which.Should().Contain("XmlReader.NoSuchDtdInfo");
    }

    [Fact]
    public void The_running_System_Xml_gives_the_declared_type_of_an_attribute_of_an_undeclared_element()
    {
        var types = DtdAttributeTypes.Default;
        using var reader = DtdReader();

        var dtd = types.GetDtdInfo(reader);
        dtd.Should().NotBeNull(types.Message);
        var list = types.LookupAttributeList(dtd!, "e", "");
        list.Should().NotBeNull(types.Message);
        types.LookupAttributeType(list!, "", "k").Should().Be(XmlTokenizedType.ID, types.Message);
        types.LookupAttributeType(list!, "", "ref").Should().Be(XmlTokenizedType.IDREF, types.Message);
        types.LookupAttributeType(list!, "", "none").Should().BeNull();
        types.LookupAttributeList(dtd!, "other", "").Should().BeNull();
    }

    /// <summary>A DTD-validating reader positioned on the document type of an ATTLIST-only DTD.</summary>
    private static XmlReader DtdReader()
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, ValidationType = ValidationType.DTD };
        settings.ValidationEventHandler += static (_, _) => { };
        var reader = XmlReader.Create(
            new StringReader("""<!DOCTYPE r [ <!ATTLIST e k ID #IMPLIED ref IDREF #IMPLIED> ]><r><e k="a" ref="a"/></r>"""),
            settings);
        while (reader.Read() && reader.NodeType != XmlNodeType.DocumentType)
        {
        }
        return reader;
    }

    private sealed class CollectingListener : TraceListener
    {
        private readonly List<string> _lines = [];

        public IReadOnlyList<string> Lines
        {
            get { lock (_lines) return [.. _lines]; }
        }

        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message)
        {
        }

        public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? message)
        {
            lock (_lines) _lines.Add(message ?? "");
        }

        public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? format, params object?[]? args)
        {
            lock (_lines) _lines.Add(args is null || format is null ? format ?? "" : string.Format(System.Globalization.CultureInfo.InvariantCulture, format, args));
        }
    }
}
