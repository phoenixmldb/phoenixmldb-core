using AwesomeAssertions;
using PhoenixmlDb.Xdm.Parsing;
using Xunit;

namespace PhoenixmlDb.Xdm.Tests.Parsing;

/// <summary>
/// <see cref="XmlDocumentParser.DtdAttributeTypesAvailable"/>: a host can ask, at startup, whether
/// the parser can read DTD attribute types on this runtime.
/// </summary>
public sealed class DtdAttributeTypesAvailableTests
{
    [Fact]
    public void Dtd_attribute_types_are_available_on_this_target_framework()
    {
        XmlDocumentParser.DtdAttributeTypesAvailable.Should().BeTrue(DtdAttributeTypes.Default.Message);
    }

    [Fact]
    public void The_flag_is_true_exactly_when_every_reflected_member_resolved()
    {
        XmlDocumentParser.DtdAttributeTypesAvailable.Should().Be(DtdAttributeTypes.Default.Problem is null);
    }
}
