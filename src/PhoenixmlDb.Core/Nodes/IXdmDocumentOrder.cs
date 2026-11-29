namespace PhoenixmlDb.Xdm.Nodes;

/// <summary>
/// A node store that gives the document order of its trees whose node ids do not follow it:
/// trees that an update changed. <see cref="XdmNode.CompareDocumentOrder"/> asks it.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="XdmNode.CompareDocumentOrder"/> compares <see cref="XdmNode.TreeOrdinal"/>, then
/// <see cref="XdmNode.Id"/>: the parser gives the ids of a tree in its document order. An update
/// that puts new nodes into a tree (an XQuery Update insert or replace, also in the modify clause
/// of a copy modify expression) gives them new ids, and the ids of the nodes already there do not
/// change, so the ids of that tree no longer follow its document order. A store that does not
/// implement this interface keeps the order of the ids after an update: a path, a union and
/// <c>&lt;&lt;</c> then put the new nodes after the nodes that were in the tree before.
/// </para>
/// <para>
/// A store that implements this interface:
/// </para>
/// <list type="number">
/// <item><description>
/// Attaches each node that it gives out or registers to itself (<see cref="XdmNode.AttachStore"/>),
/// when it loads the node and when it registers it, before another thread can read the node.
/// </description></item>
/// <item><description>
/// Implements this interface on that same object: <see cref="XdmNode.CompareDocumentOrder"/> asks
/// only when both nodes have that object as <see cref="XdmNode.Store"/>.
/// </description></item>
/// <item><description>
/// Gives all nodes of one tree one <see cref="XdmNode.TreeOrdinal"/>. A node that it puts into a
/// tree takes the ordinal of that tree. Nodes with different ordinals are in the order of the
/// ordinals, and the store is not asked for them.
/// </description></item>
/// <item><description>
/// May give one ordinal to several trees (for example, to all the trees that a query constructs).
/// </description></item>
/// </list>
/// <para>
/// For one tree ordinal, the store answers every pair of its nodes with that ordinal, or none. When
/// several trees have one ordinal and the store answers for it, it answers for all of them, the
/// trees that an update changed and the trees that no update changed, as one total order in which
/// each tree is one block. A store that answers for some pairs of an ordinal and returns
/// <c>false</c> for other pairs of it gives an order that is not transitive: some pairs are in its
/// order and the others in the order of the ids. One order that meets this rule compares keys, by
/// their first part and then their second: a node of a changed tree has the key (the id of the
/// tree's root, 1 + the node's place in a walk of the tree), and every other node with that ordinal
/// has the key (its id, 0). For the ordinal of trees that no update changed, the store returns
/// <c>false</c>, so that those nodes keep the comparison of ids.
/// </para>
/// <para>
/// The store can be asked about a node that is attached to it but that it does not hold: a
/// namespace node, which the engine makes for the namespace axis and attaches to the store of its
/// element, or a node that an update took out of the store. The store orders such a node by its
/// id, as one of the "other" nodes above (the key (its id, 0)), so that it compares with the nodes
/// of the trees that no update changed as it does by id.
/// </para>
/// <para>
/// The order the store gives is the same for the same two nodes until the store changes again;
/// after a change it gives the order of the changed tree, never an order computed before the
/// change. A store that registers the nodes of a copy modify expression's copies gets them with
/// their final children and attributes, after the modify clause's updates.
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
    /// give it (no update changed a tree with their tree ordinal).
    /// </returns>
    bool TryCompareDocumentOrder(XdmNode a, XdmNode b, out int result);
}
