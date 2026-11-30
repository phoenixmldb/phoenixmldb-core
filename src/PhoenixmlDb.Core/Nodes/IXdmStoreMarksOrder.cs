namespace PhoenixmlDb.Xdm.Nodes;

/// <summary>
/// An <see cref="IXdmDocumentOrder"/> store that marks the nodes it orders itself
/// (<see cref="XdmNode.AskStoreForOrder"/>), so that <see cref="XdmNode.CompareDocumentOrder"/>
/// asks it only for those nodes. Nodes of another <see cref="IXdmDocumentOrder"/> store are marked
/// when they are attached, and each comparison of two of them with one tree ordinal asks it.
/// </summary>
/// <remarks>
/// The store keeps this rule: every node object whose id the store orders by a walk (and not by
/// the id) is marked. The comparison then gives one total order: see
/// <see cref="XdmNode.CompareDocumentOrder"/>.
/// </remarks>
internal interface IXdmStoreMarksOrder
{
}
