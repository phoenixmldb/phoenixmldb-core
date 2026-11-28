using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using PhoenixmlDb.Core;
using PhoenixmlDb.Xdm.Nodes;
using Xunit;

namespace PhoenixmlDb.Xdm.Tests;

/// <summary>
/// <see cref="XdmNode.CompareDocumentOrder"/> asks the nodes' store (<see cref="IXdmDocumentOrder"/>)
/// for the order of a tree that an update changed: the ids of such a tree do not follow its
/// document order. The store is asked only for two nodes with the same tree ordinal and the same
/// store, and its <c>false</c> leaves the order to the ids.
/// </summary>
public class StoreDocumentOrderTests
{
    private static readonly DocumentId Doc = new(1);

    // A store that orders the nodes of one tree ordinal by a position it was given, and counts
    // the questions it is asked.
    private sealed class OrderingStore(ulong changedOrdinal, IReadOnlyDictionary<ulong, int> positions) : IXdmNodeStore, IXdmDocumentOrder
    {
        public int Asked { get; private set; }

        public bool TryCompareDocumentOrder(XdmNode a, XdmNode b, out int result)
        {
            Asked++;
            result = 0;
            if (a.TreeOrdinal != changedOrdinal)
                return false;
            result = positions[a.Id.Value].CompareTo(positions[b.Id.Value]);
            return true;
        }

        public XdmNode? GetNode(NodeId id) => null;
        public string? GetNamespaceUri(NamespaceId id) => null;
        public bool TryGetNamespaceId(string uri, out NamespaceId id) { id = NamespaceId.None; return false; }
    }

    private sealed class PlainStore : IXdmNodeStore
    {
        public XdmNode? GetNode(NodeId id) => null;
        public string? GetNamespaceUri(NamespaceId id) => null;
        public bool TryGetNamespaceId(string uri, out NamespaceId id) { id = NamespaceId.None; return false; }
    }

    private static XdmText Node(ulong treeOrdinal, ulong id, IXdmNodeStore? store)
    {
        var node = new XdmText { Id = new NodeId(id), Document = Doc, TreeOrdinal = treeOrdinal, Value = "x" };
        if (store is not null)
            node.AttachStore(store);
        return node;
    }

    // Ids 1, 2, 3, 4 in the order 1, 3, 4, 2: nodes 3 and 4 were put between 1 and 2.
    private static OrderingStore ChangedStore() => new(5, new Dictionary<ulong, int> { [1] = 0, [3] = 1, [4] = 2, [2] = 3 });

    [Fact]
    public void The_store_orders_the_nodes_of_a_changed_tree()
    {
        var store = ChangedStore();
        var nodes = new List<XdmNode> { Node(5, 1, store), Node(5, 2, store), Node(5, 3, store), Node(5, 4, store) };

        nodes.Sort(XdmNode.CompareDocumentOrder);

        nodes.Select(n => n.Id.Value).Should().Equal(1UL, 3UL, 4UL, 2UL);
        store.Asked.Should().BePositive();
    }

    [Fact]
    public void The_store_gives_the_sign_for_both_argument_orders()
    {
        var store = ChangedStore();
        var two = Node(5, 2, store);
        var three = Node(5, 3, store);

        XdmNode.CompareDocumentOrder(three, two).Should().BeNegative();
        XdmNode.CompareDocumentOrder(two, three).Should().BePositive();
    }

    [Fact]
    public void When_the_store_does_not_order_a_tree_the_ids_decide()
    {
        var store = ChangedStore();
        var two = Node(6, 2, store);
        var three = Node(6, 3, store);

        XdmNode.CompareDocumentOrder(three, two).Should().BePositive();
        XdmNode.CompareDocumentOrder(two, three).Should().BeNegative();
        store.Asked.Should().Be(2);
    }

    [Fact]
    public void The_tree_ordinal_decides_before_the_store_is_asked()
    {
        var store = ChangedStore();
        var earlierTree = Node(4, 3, store);
        var changedTree = Node(5, 1, store);

        XdmNode.CompareDocumentOrder(changedTree, earlierTree).Should().BePositive();
        XdmNode.CompareDocumentOrder(earlierTree, changedTree).Should().BeNegative();
        store.Asked.Should().Be(0);
    }

    [Fact]
    public void Nodes_of_two_stores_are_compared_by_id_and_neither_store_is_asked()
    {
        var first = ChangedStore();
        var second = ChangedStore();
        var two = Node(5, 2, first);
        var three = Node(5, 3, second);

        XdmNode.CompareDocumentOrder(three, two).Should().BePositive();
        XdmNode.CompareDocumentOrder(two, three).Should().BeNegative();
        first.Asked.Should().Be(0);
        second.Asked.Should().Be(0);
    }

    [Fact]
    public void A_node_with_no_store_is_compared_by_id()
    {
        var store = ChangedStore();
        var two = Node(5, 2, store);
        var three = Node(5, 3, store: null);

        XdmNode.CompareDocumentOrder(three, two).Should().BePositive();
        XdmNode.CompareDocumentOrder(two, three).Should().BeNegative();
        store.Asked.Should().Be(0);
    }

    [Fact]
    public void A_store_that_keeps_no_order_of_its_own_leaves_the_order_to_the_ids()
    {
        var store = new PlainStore();
        var nodes = new List<XdmNode> { Node(5, 2, store), Node(5, 4, store), Node(5, 1, store), Node(5, 3, store) };

        nodes.Sort(XdmNode.CompareDocumentOrder);

        nodes.Select(n => n.Id.Value).Should().Equal(1UL, 2UL, 3UL, 4UL);
    }

    // Parent is held as a value and a flag (so the node keeps its size); it reads back as it was set.
    [Fact]
    public void Parent_reads_back_as_it_was_set()
    {
        var node = Node(5, 1, store: null);
        node.Parent.Should().BeNull();
        node.Parent = new NodeId(0);
        node.Parent.Should().Be(new NodeId(0));
        node.Parent = new NodeId(ulong.MaxValue);
        node.Parent.Should().Be(new NodeId(ulong.MaxValue));
        node.Parent = null;
        node.Parent.Should().BeNull();
    }

    [Fact]
    public void The_same_node_is_at_the_same_position()
    {
        var store = ChangedStore();
        var three = Node(5, 3, store);

        XdmNode.CompareDocumentOrder(three, three).Should().Be(0);
    }
}
