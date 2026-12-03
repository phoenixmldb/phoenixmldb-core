namespace PhoenixmlDb.Core.Xml;

/// <summary>
/// Enforces XInclude expansion resource limits (descent depth, produced-node budget, resources
/// asked for and bytes read) and carries
/// the <c>xpath1()</c> evaluation timeout. One instance is created per <see cref="XIncludeProcessor.Expand"/>
/// call and threaded through every recursive path, so a bound cannot be silently skipped on one
/// path (the root cause of the resource-safety audit findings). Single-threaded; not reusable.
/// </summary>
internal sealed class XIncludeLimiter
{
    private readonly int _maxDepth;       // <= 0 → unlimited
    private readonly long _maxNodes;      // <= 0 → unlimited
    private readonly int _maxRequests;    // <= 0 → unlimited
    private readonly long _maxBytes;      // <= 0 → unlimited
    private long _nodesConsumed;
    private long _bytesConsumed;
    private int _requests;
    private int _depth;

    public XIncludeLimiter(XIncludeOptions options)
    {
        _maxDepth = options.MaxExpansionDepth;
        _maxNodes = options.MaxExpandedNodes;
        _maxRequests = options.MaxResourceRequests;
        _maxBytes = options.MaxTotalResourceBytes;
        XPathTimeoutMs = options.MaxXPathEvalMilliseconds;
    }

    /// <summary>The per-<c>xpath1()</c> wall-clock budget in ms (&lt;= 0 = unlimited).</summary>
    public int XPathTimeoutMs { get; }

    /// <summary>
    /// Whether the produced-node budget is active. Lets callers skip the (O(subtree)) node count
    /// entirely when the budget is disabled, so <c>&lt;= 0</c> is truly free.
    /// </summary>
    public bool NodeBudgetEnabled => _maxNodes > 0;

    /// <summary>Increments the descent depth; throws fatal <see cref="XIncludeErrorKind.LimitExceeded"/> past the cap.</summary>
    public void EnterExpansion()
    {
        _depth++;
        if (_maxDepth > 0 && _depth > _maxDepth)
        {
            throw new XIncludeException(XIncludeErrorKind.LimitExceeded, isFatal: true,
                $"XInclude expansion depth exceeded MaxExpansionDepth ({_maxDepth}).");
        }
    }

    /// <summary>Decrements the descent depth. Call in a <c>finally</c> paired with <see cref="EnterExpansion"/>.</summary>
    public void ExitExpansion() => _depth--;

    /// <summary>Charges <paramref name="n"/> produced nodes against the budget; throws fatal <see cref="XIncludeErrorKind.LimitExceeded"/> on breach.</summary>
    public void ConsumeNodes(long n)
    {
        if (_maxNodes <= 0) return;
        _nodesConsumed += n;
        if (_nodesConsumed > _maxNodes)
        {
            throw new XIncludeException(XIncludeErrorKind.LimitExceeded, isFatal: true,
                $"XInclude produced more than MaxExpandedNodes ({_maxNodes}) nodes.");
        }
    }

    /// <summary>Counts one request to a resolver, before it is made; throws fatal <see cref="XIncludeErrorKind.LimitExceeded"/> past the cap.</summary>
    public void CountResourceRequest()
    {
        if (_maxRequests <= 0) return;
        if (_requests >= _maxRequests)
        {
            throw new XIncludeException(XIncludeErrorKind.LimitExceeded, isFatal: true,
                $"XInclude asked for more than MaxResourceRequests ({_maxRequests}) resources.");
        }

        _requests++;
    }

    /// <summary>How many more bytes may be read from resources.</summary>
    public long ResourceBytesLeft => _maxBytes > 0 ? Math.Max(0, _maxBytes - _bytesConsumed) : long.MaxValue;

    /// <summary>Charges <paramref name="n"/> bytes read from a resource; throws fatal <see cref="XIncludeErrorKind.LimitExceeded"/> on breach.</summary>
    public void ConsumeResourceBytes(int n)
    {
        if (_maxBytes <= 0) return;
        var left = ResourceBytesLeft;
        _bytesConsumed += Math.Min(n, left);
        if (n > left)
        {
            throw new XIncludeException(XIncludeErrorKind.LimitExceeded, isFatal: true,
                $"XInclude read more than MaxTotalResourceBytes ({_maxBytes}) bytes.");
        }
    }
}
