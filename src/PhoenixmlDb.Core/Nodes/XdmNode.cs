using System;
using System.Threading;
using PhoenixmlDb.Core;

namespace PhoenixmlDb.Xdm.Nodes;

/// <summary>
/// Abstract base class for all XDM (XPath Data Model) nodes, representing the in-memory
/// structure of XML and JSON documents as defined by the W3C XDM specification.
/// </summary>
/// <remarks>
/// <para>
/// The XDM defines seven node kinds: <see cref="XdmNodeKind.Document"/>,
/// <see cref="XdmNodeKind.Element"/>, <see cref="XdmNodeKind.Attribute"/>,
/// <see cref="XdmNodeKind.Text"/>, <see cref="XdmNodeKind.Comment"/>,
/// <see cref="XdmNodeKind.ProcessingInstruction"/>, and <see cref="XdmNodeKind.Namespace"/>.
/// Each is represented by a concrete subclass of <c>XdmNode</c>.
/// </para>
/// <para>
/// <b>Navigation:</b> Every node except the document root has a <see cref="Parent"/> property
/// pointing to its containing node. To access children or attributes, cast the node to
/// <see cref="XdmElement"/> or <see cref="XdmDocument"/> and use their child/attribute lists.
/// Children and attributes are referenced by <see cref="NodeId"/>, which must be resolved
/// through a node lookup function (e.g., the one provided by the storage layer).
/// </para>
/// <para>
/// <b>Values:</b> <see cref="StringValue"/> returns the text content of the node as defined
/// by the XDM <c>dm:string-value</c> accessor. For element and document nodes, this is the
/// concatenation of all descendant text nodes. <see cref="TypedValue"/> returns the
/// schema-typed value (<c>dm:typed-value</c>), which is <c>xs:untypedAtomic</c> for
/// unvalidated content.
/// </para>
/// <para>
/// <b>Identity:</b> The <see cref="Id"/> property is a storage-assigned identifier used
/// for efficient node lookup and parent/child references. It is <em>not</em> related to
/// the <c>xml:id</c> attribute or the XDM <c>dm:is</c> identity function.
/// </para>
/// </remarks>
/// <example>
/// Checking a node's kind and accessing its value:
/// <code>
/// XdmNode node = ...;
/// if (node.IsElement)
/// {
///     var element = (XdmElement)node;
///     Console.WriteLine($"Element: {element.NodeName}");
///     Console.WriteLine($"Text content: {element.StringValue}");
/// }
/// </code>
/// </example>
public abstract class XdmNode
{
    /// <summary>
    /// Unique storage identifier for this node, assigned during parsing or construction.
    /// </summary>
    /// <remarks>
    /// This identifier is used internally for parent/child references and node lookup.
    /// It is a monotonically increasing value assigned by <see cref="Parsing.XmlDocumentParser"/>
    /// and has no relationship to <c>xml:id</c> attributes in the source document.
    /// </remarks>
    public required NodeId Id { get; init; }

    /// <summary>
    /// Store-global monotonic ordinal identifying the tree (parsed document or constructed
    /// subtree) this node belongs to, used as the primary key of XDM document order.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="Id"/> (<see cref="NodeId"/>) is only unique within a single
    /// <c>XdmDocumentStore</c>; nodes drawn from two independently-parsed stores can collide on
    /// <see cref="NodeId"/>. Document order is therefore defined as the pair
    /// <c>(TreeOrdinal, Id)</c>: <see cref="TreeOrdinal"/> groups nodes by their originating tree
    /// with a store-global counter, and <see cref="Id"/> orders nodes within a tree that no update
    /// changed (the store orders a changed tree: <see cref="IXdmDocumentOrder"/>).
    /// </para>
    /// <para>
    /// The default is <c>0</c> so that nodes constructed without a store (unit tests, ad-hoc
    /// construction) compare purely by <see cref="Id"/>, preserving legacy single-store ordering.
    /// The XQuery store assigns parse-time ordinals before construction-time ordinals within a
    /// query, so constructed trees receive higher ordinals and continue to sort last.
    /// </para>
    /// <para>
    /// The setter exists so the storage layer can stamp a tree's ordinal onto every node after
    /// the parser (which has no notion of store-global ordinals) has produced them, and onto
    /// constructed nodes at registration time. Like <see cref="Parent"/> and <see cref="BaseUri"/>,
    /// it is mutable only to support tree assembly.
    /// </para>
    /// </remarks>
    public ulong TreeOrdinal { get; set; }

    /// <summary>
    /// The identifier of the document that contains this node.
    /// </summary>
    /// <remarks>
    /// Every node belongs to exactly one document. This property links the node back to
    /// its owning document, which is necessary for storage operations and cross-document
    /// identity comparisons.
    /// </remarks>
    public required DocumentId Document { get; init; }

    /// <summary>
    /// Line number where this node starts in its source document, 1-based.
    /// Zero means "no source position" (synthesized node).
    /// </summary>
    /// <remarks>
    /// Populated by <see cref="Parsing.XmlDocumentParser"/> via <c>IXmlLineInfo</c> during parse.
    /// Nodes constructed programmatically (e.g. via editor Insert commands) default to 0.
    /// </remarks>
    public int SourceLine { get; init; }

    /// <summary>
    /// Column number where this node starts in its source document, 1-based.
    /// Zero means "no source position" (synthesized node).
    /// </summary>
    /// <remarks>
    /// Populated by <see cref="Parsing.XmlDocumentParser"/> via <c>IXmlLineInfo</c> during parse.
    /// Nodes constructed programmatically (e.g. via editor Insert commands) default to 0.
    /// </remarks>
    public int SourceColumn { get; init; }

    /// <summary>
    /// The kind of this node (element, attribute, text, etc.).
    /// </summary>
    /// <remarks>
    /// Each concrete subclass returns a fixed value. Use the convenience properties
    /// (<see cref="IsElement"/>, <see cref="IsAttribute"/>, etc.) or the <see cref="Is"/>
    /// method for readable kind checks.
    /// </remarks>
    public abstract XdmNodeKind NodeKind { get; }

    /// <summary>
    /// The parent node's identifier, or <c>null</c> for document nodes (which have no parent).
    /// </summary>
    /// <remarks>
    /// <para>
    /// In the XDM, every node except the document root has a parent. Element children,
    /// attributes, and namespace nodes all point back to their owning element. The parent
    /// of a top-level element, comment, or processing instruction is the document node.
    /// </para>
    /// <para>
    /// This property is mutable to support tree construction scenarios where the parent
    /// is assigned after the child node is created.
    /// </para>
    /// </remarks>
    public NodeId? Parent
    {
        get => _hasParent ? new NodeId(_parent) : null;
        set
        {
            _parent = value?.Value ?? 0;
            _hasParent = value.HasValue;
        }
    }

    // Parent, held as a value and a flag rather than a NodeId? (16 bytes with its padding), so
    // _asksStoreForOrder takes no room of its own: a node is no larger than before it.
    private ulong _parent;
    private bool _hasParent;

    /// <summary>
    /// The string value of this node, as defined by the XDM <c>dm:string-value</c> accessor.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The meaning depends on the node kind:
    /// for text, comment, and PI nodes, it is the node's own text content;
    /// for attribute nodes, it is the attribute value;
    /// for element and document nodes, it is the concatenation of all descendant text nodes.
    /// </para>
    /// <para>
    /// For <see cref="XdmElement"/> and <see cref="XdmDocument"/>, the string value requires a
    /// tree traversal. A node built by the parser has it computed up front. A node reconstructed
    /// from storage does not, and must carry a <see cref="StringValueResolver"/> so the traversal
    /// can be performed on first read — see that property for why this matters.
    /// </para>
    /// </remarks>
    public abstract string StringValue { get; }

    /// <summary>
    /// Computes the string value of a node whose value was not known at construction time.
    /// </summary>
    /// <param name="node">The node whose descendant text is to be concatenated.</param>
    /// <returns>The XDM string value. The empty string is a legitimate result.</returns>
    public delegate string XdmStringValueResolver(XdmNode node);

    /// <summary>
    /// Supplies <see cref="StringValue"/> on first read for a node whose value could not be
    /// computed when it was constructed. Required for element and document nodes reconstructed
    /// from storage, whose children are resolved lazily and so cannot be walked at build time.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This exists because "not computed yet" and "genuinely empty" used to be the same
    /// observable value. <see cref="StringValue"/> returned <see cref="string.Empty"/> for both,
    /// so a node read from storage atomized to <c>""</c> and no caller could tell. Paths that
    /// walk children (<c>fn:string</c>, explicit casts) saw the text; paths that read the cached
    /// value (implicit atomization — numeric aggregates, general comparison) saw <c>""</c>. The
    /// same query answered differently depending on what wrapped it, with no error raised.
    /// </para>
    /// <para>
    /// A resolver is a SUPPORTED way for a storage layer outside this assembly to supply that
    /// traversal. It replaces reaching the internal backing field, which only assemblies named
    /// in <c>InternalsVisibleTo</c> could ever do — a list that does not, and should not,
    /// include the storage layer.
    /// </para>
    /// <para>
    /// The resolved value is cached, so the resolver runs at most once per node. It must not
    /// return <c>null</c>; a node with no descendant text resolves to the empty string.
    /// </para>
    /// </remarks>
    public XdmStringValueResolver? StringValueResolver { get; init; }

    /// <summary>
    /// The name of the <see cref="AppContext"/> switch backing <see cref="StrictStringValue"/>.
    /// </summary>
    public const string StrictStringValueSwitchName = "PhoenixmlDb.Xdm.StrictStringValue";

    private static bool s_strictStringValue = StrictStringValueFromSwitch();

    /// <summary>What the AppContext switch says now: on, unless it is set and says off.</summary>
    internal static bool StrictStringValueFromSwitch() =>
        !AppContext.TryGetSwitch(StrictStringValueSwitchName, out var enabled) || enabled;

    /// <summary>
    /// When enabled, which is the default, reading <see cref="StringValue"/> on an element or
    /// document that has children but NEITHER a computed value NOR a
    /// <see cref="StringValueResolver"/> throws instead of returning the empty string.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Such a node has a string value, the text below it; what is missing is any way to read it.
    /// The empty string for it is a wrong answer that looks like a right one: "not computed" and
    /// "genuinely empty" are the same observable value, so the node atomizes to <c>""</c> and no
    /// caller can tell. That is how queries over stored documents came to match nothing and to
    /// sum to nothing with no error raised (phoenixmldb/phoenixmldb-core#4). It is a defect of
    /// whatever built the node, and it is reported as one.
    /// </para>
    /// <para>
    /// It was off by default through 2.3. A host that meets the exception and cannot fix the
    /// cause at once can switch it off, in code, or without recompiling via the AppContext
    /// switch <c>PhoenixmlDb.Xdm.StrictStringValue</c> — in a <c>runtimeconfig.template.json</c>:
    /// <code>{ "configProperties": { "PhoenixmlDb.Xdm.StrictStringValue": false } }</code>
    /// The switch is read once at type initialization; the property is authoritative afterwards.
    /// </para>
    /// </remarks>
    public static bool StrictStringValue
    {
        get => Volatile.Read(ref s_strictStringValue);
        set => Volatile.Write(ref s_strictStringValue, value);
    }

    /// <summary>
    /// Produces the value an element or document reports when it has no computed string value and
    /// no resolver: the empty string, or an exception under <see cref="StrictStringValue"/>.
    /// </summary>
    /// <param name="node">The node being read, named in the exception message.</param>
    private protected static string UnresolvedStringValue(XdmNode node) =>
        StrictStringValue
            ? throw new InvalidOperationException(
                $"The string value of this {node.NodeKind} node was never computed and no "
                + $"{nameof(StringValueResolver)} was supplied, so it cannot be determined. "
                + "Returning the empty string here would be indistinguishable from a genuinely "
                + "empty node. A node reconstructed from storage must be given a resolver "
                + "(NodeReader takes one), and a node built in memory its value. To get the "
                + $"empty string instead, set {nameof(XdmNode)}.{nameof(StrictStringValue)} to false.")
            : string.Empty;

    /// <summary>
    /// The typed value of this node, as defined by the XDM <c>dm:typed-value</c> accessor.
    /// </summary>
    /// <remarks>
    /// For unvalidated (non-schema-validated) documents, element content returns
    /// <see cref="XdmType.UntypedAtomic"/> and attribute values return
    /// <see cref="XdmType.UntypedAtomic"/>. Schema-validated documents may return
    /// more specific types (e.g., <see cref="XdmType.XsInteger"/> for an <c>xs:integer</c>
    /// typed attribute).
    /// </remarks>
    public abstract XdmValue TypedValue { get; }

    /// <summary>
    /// The qualified name of this node (<c>dm:node-name</c>), or <c>null</c> for node kinds
    /// that have no name (text, comment, document).
    /// </summary>
    /// <remarks>
    /// Elements and attributes always have a name. Processing instructions have a name
    /// with no namespace. Namespace nodes use the prefix as the local name.
    /// Text, comment, and document nodes return <c>null</c>.
    /// </remarks>
    public virtual XdmQName? NodeName => null;

    /// <summary>
    /// The base URI for this node (<c>dm:base-uri</c>), used for resolving relative URIs.
    /// </summary>
    /// <remarks>
    /// For document nodes, this defaults to the document URI. For other nodes, it is typically
    /// inherited from the parent or set explicitly via <c>xml:base</c> attributes. The base URI
    /// is essential for functions like <c>fn:resolve-uri()</c> and <c>fn:doc()</c>.
    /// </remarks>
    public virtual string? BaseUri { get; set; }

    /// <summary>
    /// Base URI inherited from the source element during <c>xsl:copy</c> operations.
    /// </summary>
    /// <remarks>
    /// This is a fallback for orphaned nodes (those with no parent and no <c>xml:base</c>).
    /// Unlike <see cref="BaseUri"/>, which is entity-derived and overrides the parent's base URI,
    /// this value is only consulted when no parent base URI is available. It preserves the
    /// original document context for nodes extracted during XSLT transformations.
    /// </remarks>
    public string? CopySourceBaseUri { get; set; }

    private IXdmNodeStore? _store;

    // CompareDocumentOrder asks the node's store for the order (IXdmDocumentOrder) only when one of
    // the two nodes has this mark; for other nodes it compares ids. A node of an IXdmDocumentOrder
    // store gets it when it is attached; a store that marks its own nodes (IXdmStoreMarksOrder)
    // sets it only on the nodes it orders, so a comparison of nodes of trees that no update
    // changed does not call the store. It goes from false to true only.
    private bool _asksStoreForOrder;

    /// <summary>
    /// The store that holds this node, or <c>null</c> when no store has attached it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The node's <see cref="NodeId"/>s (children, attributes, parent) and its name's
    /// <see cref="NamespaceId"/> are resolved in this store. A node that no store attached is
    /// resolved in the store the engine works in, as before this property existed.
    /// </para>
    /// <para>
    /// The node keeps its store reachable: a caller that keeps a node keeps the store and every
    /// node in it. This is what lets the node stay navigable after the query or transformation
    /// that made it has finished.
    /// </para>
    /// </remarks>
    public IXdmNodeStore? Store => Volatile.Read(ref _store);

    /// <summary>
    /// Attaches this node to the store that holds it. A store calls this once for each node it
    /// holds.
    /// </summary>
    /// <param name="store">The store that holds this node.</param>
    /// <remarks>
    /// The attachment is set once and is safe on several threads at once. Attaching the node to
    /// the store it is already attached to does nothing. Attach a node before another thread can
    /// read it: the store gives it its ids, and, for a store that implements
    /// <see cref="IXdmDocumentOrder"/>, its document order.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="store"/> is <c>null</c>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The node is already attached to another store. One node object cannot belong to two
    /// stores: its ids would be resolved in the wrong one. Copy the node into the second store
    /// instead.
    /// </exception>
    public void AttachStore(IXdmNodeStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        var previous = Volatile.Read(ref _store);
        if (previous == null)
        {
            // The mark is written before the store is published, and CompareExchange is a full
            // fence: a thread that sees the store sees the mark. When the exchange fails, a mark
            // can stay on a node of another store; it costs a call to that store's order, which
            // the comparison makes only through a type test.
            if (store is IXdmDocumentOrder && store is not IXdmStoreMarksOrder)
                Volatile.Write(ref _asksStoreForOrder, true);
            previous = Interlocked.CompareExchange(ref _store, store, null);
            if (previous == null)
                return;
        }
        if (!ReferenceEquals(previous, store))
            throw new InvalidOperationException(
                $"Node {Id} is already attached to another node store ({previous.GetType().Name}); "
                + $"it cannot also be attached to {store.GetType().Name}. Copy the node into that store instead.");
    }

    /// <summary>
    /// The value key that identifies this node: the pair <c>(TreeOrdinal, Id)</c>. It also gives
    /// the document order of nodes whose tree no update changed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Use this key for document-order dedup (in place of a bare <see cref="NodeId"/> set) and
    /// for node identity (<c>is</c>), so that distinct nodes from independently-parsed stores that
    /// share a <see cref="NodeId"/> are not conflated.
    /// </para>
    /// <para>
    /// Do not sort by it: after an update put new nodes into a tree, the ids of that tree do not
    /// follow its document order (see <see cref="IXdmDocumentOrder"/>). Sort with
    /// <see cref="CompareDocumentOrder"/>.
    /// </para>
    /// </remarks>
    public (ulong TreeOrdinal, NodeId Id) DocumentOrderKey => (TreeOrdinal, Id);

    /// <summary>
    /// Marks this node so that <see cref="CompareDocumentOrder"/> asks its store for its order. A
    /// store that marks its own nodes (<see cref="IXdmStoreMarksOrder"/>) calls it for every node
    /// object whose id it orders.
    /// </summary>
    internal void AskStoreForOrder() => Volatile.Write(ref _asksStoreForOrder, true);

    /// <summary><c>true</c> when <see cref="CompareDocumentOrder"/> asks this node's store for its order.</summary>
    internal bool AsksStoreForOrder => Volatile.Read(ref _asksStoreForOrder);

    /// <summary>
    /// Compares two nodes in XDM document order: by <see cref="TreeOrdinal"/>, then by the order
    /// of their store for a tree that an update changed (<see cref="IXdmDocumentOrder"/>), else by
    /// <see cref="Id"/>.
    /// </summary>
    /// <param name="a">The first node.</param>
    /// <param name="b">The second node.</param>
    /// <returns>
    /// A negative value if <paramref name="a"/> precedes <paramref name="b"/>, a positive value if
    /// it follows, and zero if they occupy the same position (same tree and same node id).
    /// </returns>
    /// <remarks>
    /// <para>
    /// <see cref="TreeOrdinal"/> is compared first (grouping nodes by their originating tree via a
    /// store-global counter), then the nodes within a tree. It is the single canonical comparison
    /// for all document-order sort, union, intersect, except, and <c>&lt;&lt;</c>/<c>&gt;&gt;</c>
    /// sites.
    /// </para>
    /// <para>
    /// This is a total order only for nodes whose stores meet the rules of
    /// <see cref="IXdmDocumentOrder"/>. In particular, a node of another store, or a node with no
    /// <see cref="Store"/>, must not have a tree ordinal of a store that implements that interface
    /// when it can be compared with that store's nodes. Otherwise the comparisons can form a cycle,
    /// and a sort can give a wrong order or fail.
    /// </para>
    /// <para>
    /// Within a tree, the ids decide: the parser gives them in document order. An update gives new
    /// nodes new ids wherever it puts them, so a store that changes its trees orders them
    /// (<see cref="IXdmDocumentOrder"/>). When both nodes have the same <see cref="Store"/>, that
    /// store implements the interface, and one of the two nodes is marked to ask it, the store is
    /// asked first. It returns <c>false</c> for a tree ordinal with no changed tree, and the ids
    /// decide.
    /// </para>
    /// <para>
    /// Why the order of one store's nodes is total when only some of them are marked (a store that
    /// marks its own nodes, <see cref="IXdmStoreMarksOrder"/>): the store's key of a node that it
    /// orders by a walk is (its tree's root id, its place in the walk + 1); of every other node,
    /// (its id, 0). The store keeps the rule that every node object whose id it orders is marked.
    /// So an unmarked node has the key (id, 0), and a comparison of two unmarked nodes by id gives
    /// the same result as a comparison of their keys. Every pair of nodes of one store with one
    /// tree ordinal is then compared by key; keys are unique (ids are, and the two kinds differ in
    /// the second part), so their order is total and transitive.
    /// </para>
    /// </remarks>
    public static int CompareDocumentOrder(XdmNode a, XdmNode b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        int ordinalCompare = a.TreeOrdinal.CompareTo(b.TreeOrdinal);
        if (ordinalCompare != 0)
            return ordinalCompare;
        if ((a._asksStoreForOrder || b._asksStoreForOrder)
            && a._store is IXdmDocumentOrder order && ReferenceEquals(order, b._store)
            && order.TryCompareDocumentOrder(a, b, out var result))
            return result;
        return a.Id.CompareTo(b.Id);
    }

    /// <summary>
    /// Returns <c>true</c> if this node has the specified <paramref name="kind"/>.
    /// </summary>
    /// <param name="kind">The node kind to test against.</param>
    public bool Is(XdmNodeKind kind) => NodeKind == kind;

    /// <summary>
    /// Returns <c>true</c> if this node is a <see cref="XdmDocument"/> node.
    /// </summary>
    public bool IsDocument => NodeKind == XdmNodeKind.Document;

    /// <summary>
    /// Returns <c>true</c> if this node is an <see cref="XdmElement"/> node.
    /// </summary>
    public bool IsElement => NodeKind == XdmNodeKind.Element;

    /// <summary>
    /// Returns <c>true</c> if this node is an <see cref="XdmAttribute"/> node.
    /// </summary>
    public bool IsAttribute => NodeKind == XdmNodeKind.Attribute;

    /// <summary>
    /// Returns <c>true</c> if this node is an <see cref="XdmText"/> node.
    /// </summary>
    public bool IsText => NodeKind == XdmNodeKind.Text;

    /// <summary>
    /// Returns <c>true</c> if this node is an <see cref="XdmComment"/> node.
    /// </summary>
    public bool IsComment => NodeKind == XdmNodeKind.Comment;

    /// <summary>
    /// Returns <c>true</c> if this node is an <see cref="XdmProcessingInstruction"/> node.
    /// </summary>
    public bool IsProcessingInstruction => NodeKind == XdmNodeKind.ProcessingInstruction;

    /// <summary>
    /// Returns <c>true</c> if this node is an <see cref="XdmNamespace"/> node.
    /// </summary>
    public bool IsNamespace => NodeKind == XdmNodeKind.Namespace;

    /// <summary>
    /// Returns <see cref="StringValue"/>, providing the XDM string value of this node.
    /// </summary>
    public override string ToString() => StringValue;
}
