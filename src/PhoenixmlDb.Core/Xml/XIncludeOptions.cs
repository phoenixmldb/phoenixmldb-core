namespace PhoenixmlDb.Core.Xml;

/// <summary>
/// Configures XInclude 1.0 (<c>xi:include</c>) processing.
/// </summary>
public sealed class XIncludeOptions
{
    /// <summary>
    /// Whether XInclude processing is performed at all. Defaults to <see langword="false"/>
    /// (opt-in): <see cref="XIncludeProcessor.Expand"/> then throws
    /// <see cref="System.InvalidOperationException"/> and does not change or look at the document.
    /// </summary>
    public bool Enabled { get; init; }

    /// <summary>
    /// Whether <c>http:</c> and <c>https:</c> resources may be included. Defaults to
    /// <see langword="false"/>. It never allows a file. Applies when <see cref="Resolver"/> is
    /// <see langword="null"/> and the default <see cref="LocalFileResourceResolver"/> is used; a
    /// <see cref="Resolver"/> that is set enforces its own remote-access policy. See
    /// <see cref="LocalFileResourceResolver.AllowRemote"/> for what this allows.
    /// </summary>
    public bool AllowRemote { get; init; }

    /// <summary>
    /// The maximum depth of nested <c>xi:include</c> resolution, guarding against runaway or
    /// circular includes. Defaults to 40.
    /// </summary>
    public int MaxIncludeDepth { get; init; } = 40;

    /// <summary>
    /// Maximum tree-descent recursion depth during expansion (stack-safety bound, distinct from
    /// <see cref="MaxIncludeDepth"/> which bounds nested includes). Guards against StackOverflow
    /// from deeply nested content, fallback chains, or same-document recursion. Default 5000;
    /// <c>&lt;= 0</c> = unlimited. Expansion runs on a worker thread with a large explicit stack
    /// sized to accommodate this default comfortably; raising this value far above the default (or
    /// setting it to unlimited on adversarial input) can exceed that stack and reintroduce an
    /// <em>uncatchable</em> <see cref="System.StackOverflowException"/> that crashes the process —
    /// keep it bounded and near the default range.
    /// </summary>
    public int MaxExpansionDepth { get; init; } = 5000;

    /// <summary>
    /// Maximum total number of nodes produced by expansion (size-safety bound). Guards against
    /// exponential (billion-laughs-style) blow-up. Default 10,000,000; <c>&lt;= 0</c> = unlimited.
    /// </summary>
    public long MaxExpandedNodes { get; init; } = 10_000_000;

    /// <summary>
    /// Maximum size, in bytes (and for XML also in characters), of a single fetched resource.
    /// Guards against one small include pulling in an enormous resource. Enforced by
    /// <see cref="LocalFileResourceResolver"/>, whose own
    /// <see cref="LocalFileResourceResolver.MaxResourceBytes"/> applies too: the lower of the two
    /// that are set. A custom <see cref="Resolver"/> enforces its own. Default 64 MiB;
    /// <c>&lt;= 0</c> = unlimited.
    /// </summary>
    public long MaxResourceBytes { get; init; } = 64L * 1024 * 1024;

    /// <summary>
    /// Maximum number of resources one <see cref="XIncludeProcessor.Expand"/> call asks its
    /// resolver for, whether or not it gets them: XML and text, at every level, and in
    /// <c>xi:fallback</c>. It applies to every <see cref="Resolver"/>. Passing it is fatal
    /// (<see cref="XIncludeErrorKind.LimitExceeded"/>). Default 1,024; <c>&lt;= 0</c> = unlimited.
    /// </summary>
    public int MaxResourceRequests { get; init; } = 1024;

    /// <summary>
    /// Maximum number of bytes <see cref="LocalFileResourceResolver"/> reads, in all, for one
    /// <see cref="XIncludeProcessor.Expand"/> call. Passing it is fatal
    /// (<see cref="XIncludeErrorKind.LimitExceeded"/>). Default 128 MiB; <c>&lt;= 0</c> = unlimited.
    /// </summary>
    /// <remarks>
    /// What a custom <see cref="Resolver"/> reads is not counted, also when it uses a
    /// <see cref="LocalFileResourceResolver"/> itself. This is not a limit on memory: the text and
    /// nodes made from the bytes take more. A host that expands more than one document for a
    /// request needs a limit of its own for the request.
    /// </remarks>
    public long MaxTotalResourceBytes { get; init; } = 128L * 1024 * 1024;

    /// <summary>
    /// Wall-clock budget, in milliseconds, for a single XPointer <c>xpath1()</c> evaluation.
    /// Guards against a pathological XPath over a large document. Default 5000; <c>&lt;= 0</c> =
    /// unlimited. Note: System.Xml's XPath engine cannot be cancelled mid-evaluation, so this
    /// bounds the caller's wall-clock and raises a fatal error at the deadline; an abandoned
    /// evaluation runs to completion on a dedicated background thread with a large stack (off the
    /// thread pool, so it starves neither pooled work nor the caller; XPath 1.0 always terminates).
    /// Because that thread keeps reading the document being expanded, a document that hits this
    /// deadline MUST be discarded (see <see cref="XIncludeProcessor.Expand"/>), not reused.
    /// </summary>
    public int MaxXPathEvalMilliseconds { get; init; } = 5000;

    /// <summary>
    /// The resource resolver used to dereference <c>xi:include</c> targets. When
    /// <see langword="null"/>, a <see cref="LocalFileResourceResolver"/> configured with
    /// <see cref="AllowRemote"/> is used, which reads no local file. To include local files, set
    /// one that has <see cref="LocalFileResourceResolver.AllowedRoots"/>.
    /// </summary>
    public IXmlResourceResolver? Resolver { get; init; }
}
