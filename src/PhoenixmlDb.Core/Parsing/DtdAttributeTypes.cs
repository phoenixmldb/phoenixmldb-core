using System;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Xml;

namespace PhoenixmlDb.Xdm.Parsing;

/// <summary>
/// Reads the type that a DTD's attribute-list declaration gives an attribute, from the DTD a
/// DTD-validating <see cref="XmlReader"/> has read. <see cref="XmlDocumentParser"/> uses it to set
/// <see cref="Nodes.XdmAttribute.IsId"/> and <see cref="Nodes.XdmAttribute.IsIdRef"/>.
/// </summary>
/// <remarks>
/// <para>
/// XML 1.0 section 3.3 gives an attribute its declared type whether or not the DTD declares its
/// element. The validating reader reports a type only for an attribute of a declared element, so
/// the parser also looks the attribute up in the reader's DTD.
/// </para>
/// <para>
/// System.Xml has no public member for either, so this class reflects on internal members:
/// <c>XmlReader.DtdInfo</c>, <c>IDtdInfo.LookupAttributeList</c>,
/// <c>IDtdAttributeListInfo.LookupAttribute</c>, <c>SchemaAttDef.TokenizedType</c>, and
/// <c>XmlValidatingReaderImpl.SchemaType</c> (read by the parser). <see cref="Resolve"/> checks
/// each member's shape once. When one is missing or has a different shape, <see cref="Problem"/>
/// names it, the parser marks no attribute from the DTD lookup, and the first parse that needs
/// it writes <see cref="Message"/> once with <see cref="System.Diagnostics.Trace.TraceWarning(string)"/>.
/// A test on every target framework fails with <see cref="Message"/> when <see cref="Problem"/> is
/// not null. Hosts read the result through <see cref="XmlDocumentParser.DtdAttributeTypesAvailable"/>.
/// </para>
/// </remarks>
internal sealed class DtdAttributeTypes
{
    /// <summary>The name that starts <see cref="Message"/>, so a failure or a log line can be searched for.</summary>
    internal const string GuardName = "PHOENIXMLDB_DTD_ID_REFLECTION";

    /// <summary>Why the trim analysis warnings on the reflection over System.Xml are suppressed.</summary>
    internal const string TrimJustification =
        "Every System.Xml member reflected on is named in a DynamicDependency attribute on "
        + "DtdAttributeTypes.Resolve, so trimming keeps it. Resolve checks each member's shape and "
        + "reports a missing one through DtdAttributeTypes.Problem.";

    /// <summary>The assembly that holds System.Xml's types on every target framework.</summary>
    private const string SystemXmlAssembly = "System.Private.Xml";

    private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>The members of the running System.Xml.</summary>
    internal static DtdAttributeTypes Default { get; } = Resolve();

    private readonly PropertyInfo? _dtdInfo;
    private readonly MethodInfo? _lookupAttributeList;
    private readonly MethodInfo? _lookupAttribute;
    private readonly Type? _attributeDefinitionType;
    private readonly PropertyInfo? _tokenizedType;
    private int _logged;

    private DtdAttributeTypes(
        string? problem,
        PropertyInfo? dtdInfo,
        MethodInfo? lookupAttributeList,
        MethodInfo? lookupAttribute,
        Type? attributeDefinitionType,
        PropertyInfo? tokenizedType)
    {
        Problem = problem;
        _dtdInfo = dtdInfo;
        _lookupAttributeList = lookupAttributeList;
        _lookupAttribute = lookupAttribute;
        _attributeDefinitionType = attributeDefinitionType;
        _tokenizedType = tokenizedType;
    }

    /// <summary>
    /// The internal members that are missing or have a different shape, or <see langword="null"/>
    /// when all of them were found as expected.
    /// </summary>
    internal string? Problem { get; }

    /// <summary>Whether the DTD lookup can run (its members were all found).</summary>
    internal bool IsAvailable => _tokenizedType is not null;

    /// <summary>The text a failing guard test and the log line show.</summary>
    internal string Message =>
        $"{GuardName}: System.Xml on {RuntimeInformation.FrameworkDescription} does not have the internal members "
        + "PhoenixmlDb.Core reads DTD attribute types through. Missing or changed: "
        + (Problem ?? "none")
        + ". XmlDocumentParser does not mark ID, IDREF and IDREFS attributes from DTD attribute-list "
        + "declarations, so fn:id and fn:idref do not find them. Update PhoenixmlDb.Core's DtdAttributeTypes.";

    /// <summary>
    /// Finds the internal members by name and checks their shape. The parameters exist so that a
    /// test can name a member that does not exist.
    /// </summary>
    /// <remarks>
    /// The <see cref="DynamicDependencyAttribute"/>s name each member, so that trimming keeps them
    /// in an app that keeps this method. Internal types are named by string, with their assembly,
    /// System.Private.Xml.
    /// </remarks>
    [DynamicDependency("DtdInfo", typeof(XmlReader))]
    [DynamicDependency("LookupAttributeList(System.String,System.String)", "System.Xml.IDtdInfo", SystemXmlAssembly)]
    [DynamicDependency("LookupAttribute(System.String,System.String)", "System.Xml.IDtdAttributeListInfo", SystemXmlAssembly)]
    [DynamicDependency("TokenizedType", "System.Xml.Schema.SchemaAttDef", SystemXmlAssembly)]
    [DynamicDependency("SchemaType", "System.Xml.XmlValidatingReaderImpl", SystemXmlAssembly)]
    [UnconditionalSuppressMessage("Trimming", "IL2026:RequiresUnreferencedCode", Justification = TrimJustification)]
    [UnconditionalSuppressMessage("Trimming", "IL2075:DynamicallyAccessedMembers", Justification = TrimJustification)]
    internal static DtdAttributeTypes Resolve(
        string dtdInfoProperty = "DtdInfo",
        string readerSchemaTypeProperty = "SchemaType")
    {
        var problems = new List<string>();
        var systemXml = typeof(XmlReader).Assembly;

        // XmlReader.DtdInfo: internal virtual IDtdInfo? DtdInfo { get; }
        var dtdInfo = typeof(XmlReader).GetProperty(dtdInfoProperty, InstanceMembers);
        var dtdInfoType = dtdInfo?.PropertyType;
        if (dtdInfo is null || !dtdInfo.CanRead || dtdInfo.GetIndexParameters().Length != 0
            || !IsInternalInterface(dtdInfoType, "IDtdInfo"))
        {
            problems.Add($"XmlReader.{dtdInfoProperty} (an instance property of type System.Xml.IDtdInfo)");
            dtdInfo = null;
        }

        // IDtdInfo.LookupAttributeList(string localName, string prefix): IDtdAttributeListInfo?
        // (System.Xml calls it with the element's local name first.)
        MethodInfo? lookupAttributeList = null;
        if (dtdInfo is not null)
        {
            lookupAttributeList = dtdInfoType!.GetMethod("LookupAttributeList", [typeof(string), typeof(string)]);
            if (lookupAttributeList is null || !IsInternalInterface(lookupAttributeList.ReturnType, "IDtdAttributeListInfo"))
            {
                problems.Add("IDtdInfo.LookupAttributeList(string, string) returning System.Xml.IDtdAttributeListInfo");
                lookupAttributeList = null;
            }
        }

        // IDtdAttributeListInfo.LookupAttribute(string prefix, string localName): IDtdAttributeInfo?
        MethodInfo? lookupAttribute = null;
        if (lookupAttributeList is not null)
        {
            lookupAttribute = lookupAttributeList.ReturnType.GetMethod("LookupAttribute", [typeof(string), typeof(string)]);
            if (lookupAttribute is null || !IsInternalInterface(lookupAttribute.ReturnType, "IDtdAttributeInfo"))
            {
                problems.Add("IDtdAttributeListInfo.LookupAttribute(string, string) returning System.Xml.IDtdAttributeInfo");
                lookupAttribute = null;
            }
        }

        // SchemaAttDef (the IDtdAttributeInfo the DTD parser builds).TokenizedType: XmlTokenizedType
        Type? attributeDefinitionType = null;
        PropertyInfo? tokenizedType = null;
        if (lookupAttribute is not null)
        {
            attributeDefinitionType = systemXml.GetType("System.Xml.Schema.SchemaAttDef");
            tokenizedType = attributeDefinitionType?.GetProperty("TokenizedType", InstanceMembers);
            if (attributeDefinitionType is null
                || !lookupAttribute.ReturnType.IsAssignableFrom(attributeDefinitionType)
                || tokenizedType is null || !tokenizedType.CanRead
                || tokenizedType.PropertyType != typeof(XmlTokenizedType))
            {
                problems.Add("System.Xml.Schema.SchemaAttDef.TokenizedType (an XmlTokenizedType property of an IDtdAttributeInfo)");
                attributeDefinitionType = null;
                tokenizedType = null;
            }
        }

        // XmlValidatingReaderImpl.SchemaType: object (an XmlSchemaDatatype for a DTD-typed attribute)
        var validatingReader = systemXml.GetType("System.Xml.XmlValidatingReaderImpl");
        var schemaType = validatingReader?.GetProperty(readerSchemaTypeProperty, InstanceMembers);
        if (schemaType is null || !schemaType.CanRead || schemaType.PropertyType != typeof(object))
            problems.Add($"System.Xml.XmlValidatingReaderImpl.{readerSchemaTypeProperty} (an instance property of type object)");

        return new DtdAttributeTypes(
            problems.Count == 0 ? null : string.Join("; ", problems),
            dtdInfo,
            lookupAttributeList,
            lookupAttribute,
            attributeDefinitionType,
            tokenizedType);
    }

    private static bool IsInternalInterface(Type? type, string name) =>
        type is { IsInterface: true } && type.Namespace == "System.Xml" && type.Name == name;

    /// <summary>
    /// The DTD the reader has read (an internal <c>IDtdInfo</c>), or <see langword="null"/> when it
    /// has read none. Logs <see cref="Message"/> the first time it is called when
    /// <see cref="Problem"/> is not null.
    /// </summary>
    internal object? GetDtdInfo(XmlReader reader)
    {
        if (Problem is not null)
            LogOnce();
        return _dtdInfo is null || !IsAvailable ? null : _dtdInfo.GetValue(reader);
    }

    /// <summary>
    /// The attribute-list declaration of an element (an internal <c>IDtdAttributeListInfo</c>),
    /// or <see langword="null"/> when the DTD declares no attributes for it.
    /// </summary>
    internal object? LookupAttributeList(object dtdInfo, string elementLocalName, string elementPrefix) =>
        _lookupAttributeList?.Invoke(dtdInfo, [elementLocalName, elementPrefix]);

    /// <summary>
    /// The declared type of an attribute in an attribute-list declaration, or
    /// <see langword="null"/> when the list does not declare the attribute.
    /// </summary>
    internal XmlTokenizedType? LookupAttributeType(object attributeList, string attributePrefix, string attributeLocalName)
    {
        var definition = _lookupAttribute?.Invoke(attributeList, [attributePrefix, attributeLocalName]);
        if (definition is null)
            return null;
        if (!_attributeDefinitionType!.IsInstanceOfType(definition))
        {
            // The shape check passed, but the DTD parser built another kind of definition.
            LogOnce($"; the attribute definition is a {definition.GetType().FullName}, not a System.Xml.Schema.SchemaAttDef");
            return null;
        }
        return (XmlTokenizedType)_tokenizedType!.GetValue(definition)!;
    }

    private void LogOnce(string? detail = null)
    {
        if (Interlocked.Exchange(ref _logged, 1) == 0)
            System.Diagnostics.Trace.TraceWarning(detail is null ? Message : Message + detail);
    }
}
