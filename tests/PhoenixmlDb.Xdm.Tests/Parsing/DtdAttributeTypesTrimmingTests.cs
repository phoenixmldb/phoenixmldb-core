using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Xml;
using AwesomeAssertions;
using PhoenixmlDb.Xdm.Parsing;
using Xunit;

namespace PhoenixmlDb.Xdm.Tests.Parsing;

/// <summary>
/// The System.Xml internal members that <see cref="DtdAttributeTypes"/> reflects on are named in
/// <see cref="DynamicDependencyAttribute"/>s, so that a trimmed app keeps them.
/// </summary>
public sealed class DtdAttributeTypesTrimmingTests
{
    private static readonly (string Type, string Member)[] Expected =
    [
        ("System.Xml.XmlReader", "DtdInfo"),
        ("System.Xml.IDtdInfo", "LookupAttributeList(System.String,System.String)"),
        ("System.Xml.IDtdAttributeListInfo", "LookupAttribute(System.String,System.String)"),
        ("System.Xml.Schema.SchemaAttDef", "TokenizedType"),
        ("System.Xml.XmlValidatingReaderImpl", "SchemaType"),
    ];

    [Fact]
    public void Every_reflected_System_Xml_member_is_named_in_a_DynamicDependency_on_Resolve()
    {
        var named = Dependencies()
            .Select(d => (d.TypeName ?? d.Type?.FullName ?? "", d.MemberSignature ?? ""))
            .ToList();

        named.Should().BeEquivalentTo(Expected);
    }

    [Fact]
    public void Every_DynamicDependency_on_Resolve_names_a_member_of_the_running_System_Xml()
    {
        var systemXml = typeof(XmlReader).Assembly;
        var dependencies = Dependencies();
        dependencies.Should().NotBeEmpty();

        foreach (var d in dependencies)
        {
            var type = d.Type ?? systemXml.GetType(d.TypeName!);
            type.Should().NotBeNull($"{d.TypeName} is a type of {systemXml.GetName().Name}");
            if (d.AssemblyName is not null)
                d.AssemblyName.Should().Be(systemXml.GetName().Name);

            var memberName = d.MemberSignature!.Split('(')[0];
            type!.GetMember(memberName, BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Should().NotBeEmpty($"{type.FullName} has a member {memberName}");
        }
    }

    private static List<DynamicDependencyAttribute> Dependencies() =>
        typeof(DtdAttributeTypes)
            .GetMethod(nameof(DtdAttributeTypes.Resolve), BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!
            .GetCustomAttributes<DynamicDependencyAttribute>()
            .ToList();
}
