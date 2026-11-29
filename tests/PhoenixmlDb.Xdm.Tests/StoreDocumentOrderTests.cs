using System;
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

    // A store that orders the nodes of one tree ordinal as the documented rule says: a node of the
    // changed tree by (the tree's root id, its position + 1), every other node by (its id, 0). It
    // counts the questions it is asked.
    private class OrderingStore(ulong changedOrdinal, ulong root, IReadOnlyDictionary<ulong, int> positions) : IXdmNodeStore, IXdmDocumentOrder
    {
        public int Asked { get; private set; }

        public bool TryCompareDocumentOrder(XdmNode a, XdmNode b, out int result)
        {
            Asked++;
            result = 0;
            if (a.TreeOrdinal != changedOrdinal)
                return false;
            result = Key(a).CompareTo(Key(b));
            return true;
        }

        private (ulong, long) Key(XdmNode node)
            => positions.TryGetValue(node.Id.Value, out var position) ? (root, position + 1L) : (node.Id.Value, 0L);

        public XdmNode? GetNode(NodeId id) => null;
        public string? GetNamespaceUri(NamespaceId id) => null;
        public bool TryGetNamespaceId(string uri, out NamespaceId id) { id = NamespaceId.None; return false; }
    }

    // The same store, marking the nodes it orders itself: only a comparison with a marked node asks it.
    private sealed class MarkingStore(ulong changedOrdinal, ulong root, IReadOnlyDictionary<ulong, int> positions)
        : OrderingStore(changedOrdinal, root, positions), IXdmStoreMarksOrder
    {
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
    private static OrderingStore ChangedStore() => new(5, 1, new Dictionary<ulong, int> { [1] = 0, [3] = 1, [4] = 2, [2] = 3 });

    // A changed tree with root 10, children 11 and 12, and 30 put before 11, in a tree ordinal that
    // it shares with nodes of other trees: 1 and 2 (made before it), 20 and 21 (made after it,
    // before the update), and 40.
    private static readonly Dictionary<ulong, int> SharedPositions = new() { [10] = 0, [30] = 1, [11] = 2, [12] = 3 };
    private static readonly ulong[] SharedOrder = [1, 2, 10, 30, 11, 12, 20, 21, 40];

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
    public void A_node_is_marked_to_ask_its_store_when_it_is_attached_unless_the_store_marks_its_own_nodes()
    {
        Node(5, 1, ChangedStore()).AsksStoreForOrder.Should().BeTrue();
        Node(5, 1, new PlainStore()).AsksStoreForOrder.Should().BeFalse();
        Node(5, 1, new MarkingStore(5, 10, SharedPositions)).AsksStoreForOrder.Should().BeFalse();
        Node(5, 1, store: null).AsksStoreForOrder.Should().BeFalse();
    }

    [Fact]
    public void A_store_that_marks_its_own_nodes_is_asked_only_when_one_of_the_two_nodes_is_marked()
    {
        var store = new MarkingStore(5, 10, SharedPositions);
        var inserted = Node(5, 30, store);
        var later = Node(5, 20, store);

        // Neither is marked: the ids decide, and the store is not asked.
        XdmNode.CompareDocumentOrder(inserted, later).Should().BePositive();
        store.Asked.Should().Be(0);

        // One of them is marked, either one: the store decides, for both argument orders.
        inserted.AskStoreForOrder();
        XdmNode.CompareDocumentOrder(inserted, later).Should().BeNegative();
        XdmNode.CompareDocumentOrder(later, inserted).Should().BePositive();
        store.Asked.Should().Be(2);
    }

    // Only the nodes whose ids the store orders are marked. A comparison of two unmarked nodes by id
    // gives the same result as their keys, so every pair agrees with one order: each triple is
    // consistent, and a sort of the nodes in any order gives the same list.
    [Fact]
    public void Marked_and_unmarked_nodes_of_one_tree_ordinal_are_in_one_total_order()
    {
        var store = new MarkingStore(5, 10, SharedPositions);
        var nodes = SharedOrder.Select(id => Node(5, id, store)).ToList();
        foreach (var node in nodes.Where(n => SharedPositions.ContainsKey(n.Id.Value)))
            node.AskStoreForOrder();

        foreach (var a in nodes)
        {
            foreach (var b in nodes)
            {
                Math.Sign(XdmNode.CompareDocumentOrder(a, b)).Should().Be(-Math.Sign(XdmNode.CompareDocumentOrder(b, a)), $"{a.Id} and {b.Id}");
                foreach (var c in nodes)
                {
                    if (XdmNode.CompareDocumentOrder(a, b) < 0 && XdmNode.CompareDocumentOrder(b, c) < 0)
                        XdmNode.CompareDocumentOrder(a, c).Should().BeNegative($"{a.Id} < {b.Id} < {c.Id}");
                }
            }
        }
        // Shuffles: every stride through the list that visits each node once, each from every start.
        for (var stride = 1; stride < nodes.Count; stride++)
        {
            if (System.Numerics.BigInteger.GreatestCommonDivisor(stride, nodes.Count) != 1)
                continue;
            for (var start = 0; start < nodes.Count; start++)
            {
                var shuffled = Enumerable.Range(0, nodes.Count).Select(i => nodes[(start + i * stride) % nodes.Count]).Reverse().ToList();
                shuffled.Sort(XdmNode.CompareDocumentOrder);
                shuffled.Select(n => n.Id.Value).Should().Equal(SharedOrder);
            }
        }
    }

    [Fact]
    public void The_same_node_is_at_the_same_position()
    {
        var store = ChangedStore();
        var three = Node(5, 3, store);

        XdmNode.CompareDocumentOrder(three, three).Should().Be(0);
    }
}
