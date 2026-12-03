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
/// For one tree ordinal, the answers of the store and the comparisons of ids that are used where it
/// returns <c>false</c>, or where it is not asked, must together be one total order. Core can ask a
/// host's store about any two of its nodes that have one tree ordinal: a node of such a store is
/// marked to ask it when it is attached. A store is not asked for nodes of different stores, and the
/// library's own store, which marks only the nodes whose order it gives, is not asked for two nodes
/// that are not marked: those pairs are compared by id. Return <c>false</c> for a pair only when the
/// order of their ids is their place in that order.
/// </para>
/// <para>
/// Nodes with the same ordinal in another store are compared by id with the nodes of this store,
/// and a node of another store with the same ordinal and the same id is taken for the same node
/// (<c>is</c>, the removal of duplicates and <c>fn:generate-id</c> use the pair of the ordinal and
/// the id). So the nodes of a store must have ordinals that no other store gives to its nodes. When
/// two stores use one ordinal, both the order and the identity of their nodes can be wrong. The
/// library gives the trees of its own stores ordinals that none of its other stores uses; it has no
/// public member that gives such ordinals to the trees of a host's store.
/// </para>
/// <para>
/// A node with no <see cref="XdmNode.Store"/> is also compared by id with the nodes of this store
/// that have its ordinal, so it can make a cycle with the order of a changed tree. A node with no
/// store must not have an ordinal of this store when it can be compared with this store's nodes.
/// The default ordinal is 0: do not use 0 for a tree that an update changes.
/// </para>
/// <para>
/// When several trees have one ordinal, a store that answers only for the trees that an update
/// changed, and returns <c>false</c> for the others, usually breaks this rule: some pairs are then
/// in its order and the others in the order of the ids, and the order is not transitive. One order
/// that meets the rule compares keys, by their first part and then their second: a node of a
/// changed tree has the key (the id of the tree's root, 1 + the node's place in a walk of the
/// tree), and every other node with that ordinal has the key (its id, 0). For the ordinal of trees
/// that no update changed, the store returns <c>false</c>, so that those nodes keep the comparison
/// of ids.
/// </para>
/// <para>
/// The store can be asked about a node that is attached to it but that it does not hold: a
/// namespace node, which the engine makes for the namespace axis and attaches to the store of its
/// element, or a node that an update took out of the store. The store gives such a node a place in
/// the same total order, with no exception. A store that uses the keys above gives it the key (its
/// id, 0), so that it compares with the nodes of the trees that no update changed as it does by
/// id.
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
/// <para>
/// Do not call <see cref="XdmNode.CompareDocumentOrder"/> from the method: it can call the method
/// again for the same nodes, and the calls then do not end. Where the rules above allow the order
/// of the ids, return <c>false</c>.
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
