using System;

namespace PhoenixmlDb.Xdm.Serialization;

/// <summary>
/// Flags used in node serialization header.
/// </summary>
/// <remarks>
/// <para>
/// Every node record starts with the node kind byte and then this flags byte. A bit can mean
/// different things for different node kinds, so read a bit only with the kind of its record.
/// The per-kind members (<see cref="AttributeIsId"/>, <see cref="AttributeIsIdRef"/>,
/// <see cref="ElementIsIdContent"/>) have the same values as other members.
/// Because a bit means different things per node kind, <c>ToString()</c> may print an alias name,
/// for example <c>AttributeIsId</c> for <see cref="HasChildren"/>.
/// </para>
/// <para>Bits written by Core 2.9.0 (node record format revision 2):</para>
/// <list type="table">
///   <listheader><term>Kind</term><description>Bits</description></listheader>
///   <item><term>Document</term><description>0 unused; 2 <see cref="HasChildren"/>;
///     4 <see cref="HasAttributes"/> means "has a document element"; 6 <see cref="HasPrefix"/>
///     means "has a document URI".</description></item>
///   <item><term>Element</term><description>0 <see cref="HasParent"/>; 1 <see cref="HasNamespace"/>;
///     2 <see cref="HasChildren"/>; 3 <see cref="ElementIsIdContent"/>; 4 <see cref="HasAttributes"/>;
///     5 <see cref="HasNamespaceDecls"/>; 6 <see cref="HasPrefix"/>; 7 free.</description></item>
///   <item><term>Attribute</term><description>0 <see cref="HasParent"/>; 1 <see cref="HasNamespace"/>;
///     2 <see cref="AttributeIsId"/>; 3 <see cref="AttributeIsIdRef"/>; 6 <see cref="HasPrefix"/>;
///     4, 5 and 7 free.</description></item>
/// </list>
/// <para>
/// Revision 1 is every record written by Core 2.8.1 and earlier. It never sets element bit 3 or
/// attribute bits 2 and 3, so such a record reads with the ID flags <see langword="false"/>.
/// The record has no version byte: the bits tell the revisions apart.
/// </para>
/// </remarks>
[Flags]
public enum NodeFlags : byte
{
    None = 0,
    HasParent = 1 << 0,
    HasNamespace = 1 << 1,
    HasChildren = 1 << 2,
    /// <summary>
    /// Not written or read by any record. Element records use this bit for
    /// <see cref="ElementIsIdContent"/>, and attribute records for <see cref="AttributeIsIdRef"/>.
    /// </summary>
    InlineChildren = 1 << 3,
    HasAttributes = 1 << 4,
    HasNamespaceDecls = 1 << 5,
    HasPrefix = 1 << 6,
    Compressed = 1 << 7,

    /// <summary>In an attribute record: <see cref="Nodes.XdmAttribute.IsId"/>. Bit 2, as <see cref="HasChildren"/>.</summary>
    AttributeIsId = HasChildren,
    /// <summary>In an attribute record: <see cref="Nodes.XdmAttribute.IsIdRef"/>. Bit 3, as <see cref="InlineChildren"/>.</summary>
    AttributeIsIdRef = InlineChildren,
    /// <summary>In an element record: <see cref="Nodes.XdmElement.IsIdContent"/>. Bit 3, as <see cref="InlineChildren"/>.</summary>
    ElementIsIdContent = InlineChildren
}
