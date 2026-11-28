namespace PhoenixmlDb.Xdm.Nodes;

/// <summary>
/// A node store that gives the document order of its trees whose node ids do not follow it:
/// trees that an update changed. <see cref="XdmNode.CompareDocumentOrder"/> asks it.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="XdmNode.CompareDocumentOrder"/> compares <see cref="XdmNode.TreeOrdinal"/>, then
/// <see cref="XdmNode.Id"/>: the parser gives the ids of a tree in its document order. An update
/// that puts new nodes into a tree (an XQuery Update insert or replace) gives them new ids, and
/// the ids of the nodes already there do not change, so the ids of that tree no longer follow its
/// document order. A store that changes its trees in place implements this interface
/// on the object that <see cref="XdmNode.Store"/> names, and gives the order of such a tree.
/// </para>
/// <para>
/// <see cref="XdmNode.CompareDocumentOrder"/> calls <see cref="TryCompareDocumentOrder"/> only for
/// two nodes with the same <see cref="XdmNode.TreeOrdinal"/> whose <see cref="XdmNode.Store"/> is
/// this store. When it returns <c>false</c>, the ids decide, as for a store that does not
/// implement this interface.
/// </para>
/// <para>
/// For one tree ordinal, a store answers every pair of its nodes with that ordinal, or none, so
/// that the order of those nodes is one total order: a node that the store does not order must not
/// be compared by id with nodes that it does. For the ordinal of a tree that no update changed, it
/// returns <c>false</c>, so that those nodes keep the comparison of ids. The order it gives is the
/// same for the same two nodes until the store changes again; after a change it gives the order of
/// the changed tree, never an order computed before the change.
/// </para>
/// <para>
/// The method can be called on several threads at once while the store is not changed.
/// </para>
/// </remarks>
public interface IXdmDocumentOrder
{
    /// <summary>
    /// Compares two nodes of this store with the same <see cref="XdmNode.TreeOrdinal"/> in
    /// document order, when this store keeps an order of its own for that tree ordinal.
    /// </summary>
    /// <param name="a">The first node.</param>
    /// <param name="b">The second node.</param>
    /// <param name="result">
    /// When the method returns <c>true</c>: a negative value if <paramref name="a"/> precedes
    /// <paramref name="b"/>, a positive value if it follows, and zero if they are the same node.
    /// </param>
    /// <returns>
    /// <c>true</c> when this store gives the order of the two nodes; <c>false</c> when their ids
    /// give it (no update changed their tree).
    /// </returns>
    bool TryCompareDocumentOrder(XdmNode a, XdmNode b, out int result);
}
