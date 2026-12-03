using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace PhoenixmlDb.Core.Schema;

/// <summary>How a <see cref="SchemaCache"/> keeps and re-examines what it holds, and how much it does at once.</summary>
public sealed record SchemaCacheOptions
{
    /// <summary>
    /// How long a cached schema is given out without asking whether its documents have changed.
    /// 30 seconds by default. <see cref="TimeSpan.Zero"/> asks before every use. With
    /// <see cref="Timeout.InfiniteTimeSpan"/> a gate object that has admitted the documents is
    /// not asked about that cached schema again for as long as the admission holds. It holds
    /// until that gate object refuses one of them or throws in another check, or the cache no
    /// longer has that schema.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The interval is counted from before the compilation or the check began, by
    /// <see cref="SchemaCacheOptions.TimeProvider"/>. It is also how long a gate's admission of a
    /// cached schema may be used again. It does not limit how long one check takes, or how long a
    /// schema is used once it is given out: a check that is slow can end, and its schema be given
    /// out, after the interval has passed.
    /// </para>
    /// <para>
    /// An admission is for one gate object and one cached schema. While it can be used again, it
    /// is also used for a request that spells a root in another way but finds the same schema.
    /// The gate is not asked about that spelling then. A host whose rules go by how a root is
    /// spelled sets <see cref="TimeSpan.Zero"/>, or uses a gate object for each request.
    /// </para>
    /// <para>
    /// A host that uses <b>one gate object for many requests</b> can be given a cached schema
    /// after that gate would refuse one of its documents, for example after a permission is
    /// removed. Such a host sets <see cref="TimeSpan.Zero"/>, or uses a gate object for each
    /// request: a gate object the cache has not seen is always asked first. The gate is asked
    /// before the schema is given out, and not again then, so a permission that is removed
    /// meanwhile may not be seen. What a request supplies itself is compared on every use, and a
    /// schema that has only such documents needs no gate.
    /// </para>
    /// </remarks>
    public TimeSpan CheckInterval { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The most compiled schemas kept; the least recently used goes first. 256 by default.
    /// Compilations in progress are not counted.
    /// </summary>
    public int MaxEntries { get; init; } = 256;

    /// <summary>
    /// The most compilations the cache runs at once, from 1 to 1,024. 4 by default. With the
    /// default <see cref="SchemaCompileOptions.MaxTotalBytes"/>, four of them read about 256 MiB
    /// of documents together. That is not a limit on memory: what is made from the documents
    /// takes more.
    /// </summary>
    /// <remarks>
    /// The limit is for one cache. It does not cover other caches, direct use of
    /// <see cref="SchemaCompiler"/>, or checks of a gate's versions.
    /// </remarks>
    public int MaxConcurrentCompilations { get; init; } = 4;

    /// <summary>
    /// The most requests that wait at once, for a compilation to start or for one that another
    /// request started, from 0 to 1,000,000. 256 by default. A request over the limit fails with
    /// <see cref="SchemaCacheBusyException"/>. With 0, every request that would have to wait
    /// fails; one that finds a cached schema it may have, or can compile at once, does not wait.
    /// </summary>
    public int MaxWaitingRequests { get; init; } = 256;

    /// <summary>
    /// The longest one request waits in all: more than zero, up to one day. 30 seconds by default.
    /// It then fails with <see cref="SchemaCacheBusyException"/>. Its own checks and compilation
    /// are not counted, so this does not limit what a gate or a source does.
    /// </summary>
    public TimeSpan MaxWaitTime { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The clock that <see cref="CheckInterval"/> and <see cref="MaxWaitTime"/> are measured by.
    /// The system's when null. Clocks differ in whether they count the time a system sleeps. It
    /// must not throw, and its timestamps must not go backwards. Otherwise a wait or a check can
    /// take the wrong time, and a request can fail with the wrong exception.
    /// </summary>
    public TimeProvider? TimeProvider { get; init; }
}

/// <summary>
/// Keeps compiled schemas, so that a schema is compiled once and used until one of its documents
/// changes.
/// </summary>
/// <remarks>
/// <para>
/// A schema is found by its roots in their order, the identity of the gate, the compile options
/// and the URIs of the sources that are supplied. It is out of date when any document of its
/// closure has another version than the one compiled, not only a root: a supplied
/// <see cref="SchemaSource"/> is compared by the version it carries, and any other document by
/// asking the gate (<see cref="ISchemaAccessGate.GetVersionAsync"/>). In the whole cache, the
/// same URI and version must therefore always mean the same content, in every accepted spelling
/// of the URI, whatever gate or source it comes from.
/// <see cref="ISchemaAccessGate.Identity"/> makes no exception.
/// </para>
/// <para>
/// <b>What a request is given depends on where each document comes from, on its version, and on
/// the request's own gate object.</b> The request must supply each document that a source supplied
/// when the schema was compiled, in the same version, and no document that the gate opened. Its
/// own gate object must have admitted every document the gate opened, in the same version: now, or
/// by an admission that may still be used again
/// (<see cref="SchemaCacheOptions.CheckInterval"/>). Where the origin of a document differs, or
/// the gate gives no version for one, the request compiles for itself, and that result is not
/// kept. An exception of the gate's goes to the request.
/// </para>
/// <para>
/// A schema that is given out from the cache opens nothing. It does not mean that the request
/// could open every document, or compile the schema, at that time.
/// </para>
/// <para>
/// Where a document has another version, the check ends: nothing that the schema says after that
/// document is asked of the gate. The request then compiles its own schema, or shares what
/// another such request is compiling. <b>The cached schema is replaced only when that
/// compilation has succeeded.</b> Until then, and where it fails, it stays for the requests it
/// fits. A request does this once; if the result has changed for it too, it compiles for itself.
/// </para>
/// <para>
/// Requests that arrive together for the same schema share one compilation, and each of them is
/// checked as above before it is given the result. A failure, a cancellation or a result that
/// cannot be shared is not shared: each request that was waiting compiles once for itself, and
/// that result is not kept. A compilation that fails is not kept. The schema that is given out,
/// with its
/// <see cref="CompiledSchema.SchemaSet"/> and everything in that, is shared and must not be changed.
/// </para>
/// <para>
/// Compilations and waiting requests are limited; past a limit a request fails with
/// <see cref="SchemaCacheBusyException"/>. A gate, or the function that opens a source, must not
/// call the cache that is calling it and wait for the answer. A caller must not hold a lock that a
/// gate or such a function needs. They can be called on another thread than the caller's, and
/// nothing is promised about which one. The limits do not prevent a deadlock, and do not limit
/// what a gate or such a function does.
/// </para>
/// </remarks>
public sealed class SchemaCache
{
    private const int MostConcurrentCompilations = 1024;
    private const int MostWaitingRequests = 1_000_000;

    // Keep this above Default: static fields are set in the order they are written, and the
    // constructor that makes Default reads it.
    private static readonly TimeSpan LongestWaitTime = TimeSpan.FromDays(1);

    /// <summary>
    /// A cache for the whole process, for a host that has no reason to keep its own. The engines
    /// do not use it: PhoenixmlDb.XQuery and PhoenixmlDb.Xslt keep the schemas of
    /// <c>import schema</c> and <c>xsl:import-schema</c> in a cache of their own, which checks
    /// the documents at each use.
    /// </summary>
    public static SchemaCache Default { get; } = new();

    private readonly SchemaCacheOptions _options;
    private readonly TimeProvider _time;
    private readonly Func<Uri[], ISchemaAccessGate, SchemaSource[], SchemaCompileOptions, CancellationToken, ValueTask<CompiledSchema>> _compile;

    // Guards everything below. Nothing is awaited, and no gate, source or compiler is called, under it.
    private readonly object _sync = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Flight> _flights = new(StringComparer.Ordinal);
    private readonly LinkedList<Waiter> _queue = new();
    private int _active;
    private int _waiting;
    private long _clock;

    /// <summary>Makes a cache.</summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="SchemaCacheOptions.MaxEntries"/> is less than 1,
    /// <see cref="SchemaCacheOptions.CheckInterval"/> is negative and not infinite, or another
    /// limit is outside the range it documents.
    /// </exception>
    public SchemaCache(SchemaCacheOptions? options = null)
        : this(options, static (roots, gate, sources, compileOptions, cancellationToken) =>
            SchemaCompiler.CompileAsync(roots, gate, sources, compileOptions, cancellationToken))
    {
    }

    /// <summary>For tests of the cache alone: <paramref name="compile"/> stands in for the compiler.</summary>
    internal SchemaCache(SchemaCacheOptions? options,
        Func<Uri[], ISchemaAccessGate, SchemaSource[], SchemaCompileOptions, CancellationToken, ValueTask<CompiledSchema>> compile)
    {
        _options = options ?? new SchemaCacheOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(_options.MaxEntries, 1, nameof(options));
        if (_options.CheckInterval < TimeSpan.Zero && _options.CheckInterval != Timeout.InfiniteTimeSpan)
            throw new ArgumentOutOfRangeException(nameof(options), "The check interval is negative.");
        if (_options.MaxConcurrentCompilations is < 1 or > MostConcurrentCompilations)
            throw new ArgumentOutOfRangeException(nameof(options), "The limit on compilations is out of range.");
        if (_options.MaxWaitingRequests is < 0 or > MostWaitingRequests)
            throw new ArgumentOutOfRangeException(nameof(options), "The limit on waiting requests is out of range.");
        if (_options.MaxWaitTime <= TimeSpan.Zero || _options.MaxWaitTime > LongestWaitTime)
            throw new ArgumentOutOfRangeException(nameof(options), "The longest wait is out of range.");
        _time = _options.TimeProvider ?? TimeProvider.System;
        _compile = compile;
    }

    /// <summary>How many compiled schemas the cache holds. Compilations in progress are not counted.</summary>
    public int Count
    {
        get { lock (_sync) return _entries.Count; }
    }

    internal int ActiveCompilations
    {
        get { lock (_sync) return _active; }
    }

    /// <summary>Every waiting request, in the queue or not.</summary>
    internal int WaitingRequests
    {
        get { lock (_sync) return _waiting; }
    }

    internal int QueuedRequests
    {
        get { lock (_sync) return _queue.Count; }
    }

    /// <summary>
    /// The compiled schema for <paramref name="roots"/>: the cached one where each document has the
    /// same origin and version for this request, and its gate object has admitted those that a
    /// gate opened, now or by an admission that may still be used again. Otherwise a new
    /// compilation, which can be another request's.
    /// </summary>
    /// <remarks>
    /// The gate and the sources can be called on another thread than the caller's. The caller must
    /// not hold a lock that they need.
    /// </remarks>
    /// <inheritdoc cref="SchemaCompiler.CompileAsync" path="/param"/>
    /// <inheritdoc cref="SchemaCompiler.CompileAsync" path="/exception"/>
    /// <exception cref="SchemaCacheBusyException">
    /// All the cache's compilations are in use and there is no place to wait, or the request
    /// waited too long.
    /// </exception>
    public async ValueTask<CompiledSchema> GetAsync(IEnumerable<Uri> roots, ISchemaAccessGate gate,
        IEnumerable<SchemaSource>? sources = null, SchemaCompileOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(roots);
        ArgumentNullException.ThrowIfNull(gate);
        var rootList = roots.ToArray();
        var sourceList = sources?.ToArray() ?? [];
        var compileOptions = options ?? SchemaCompileOptions.Default;
        foreach (var root in rootList)
            if (root is null || !root.IsAbsoluteUri)
                throw new ArgumentException($"A root schema needs an absolute URI; '{root}' is not one.", nameof(roots));
        var identity = gate.Identity;
        cancellationToken.ThrowIfCancellationRequested();
        if (rootList.Length == 0)
            throw new ArgumentException("At least one root schema is needed.", nameof(roots));
        var sourcesByUri = SourcesByUri(sourceList);
        var requested = SchemaCompiler.CanonicalRoots(rootList);
        foreach (var source in sourceList)
            SchemaCompiler.RequireHostUri(source.Uri);
        var request = new Request(rootList, requested, gate, sourceList, sourcesByUri, compileOptions);
        var key = KeyOf(requested, identity, sourcesByUri.Keys, compileOptions);

        var wait = new WaitBudget(_options.MaxWaitTime);
        // The entry that has changed for this request. It is found once, and then the request goes
        // round once more.
        Entry? changed = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Entry? entry;
            Flight? joined = null;
            Flight? own = null;
            Waiter? queued = null;
            lock (_sync)
            {
                // Where the entry that has changed is still there, it stays for the requests it
                // fits, until the compilation that this one starts or joins has succeeded.
                if (!_entries.TryGetValue(key, out entry) || ReferenceEquals(entry, changed))
                {
                    if (_flights.TryGetValue(key, out joined))
                    {
                        if (_waiting >= _options.MaxWaitingRequests)
                            throw new SchemaCacheBusyException();
                        _waiting++;
                    }
                    else
                    {
                        if (!TryEnter(hasPlace: false, out queued))
                            throw new SchemaCacheBusyException();
                        own = new Flight();
                        _flights.Add(key, own);
                    }
                }
            }

            if (own is not null)
                return await RunFlightAsync(key, own, queued, request, wait, cancellationToken).ConfigureAwait(false);
            if (joined is not null)
            {
                entry = await JoinAsync(joined, wait, cancellationToken).ConfigureAwait(false);
                // Nothing was shared. The request keeps its waiting place and compiles for itself.
                if (entry is null)
                    return await CompileDirectAsync(request, hasPlace: true, wait, cancellationToken).ConfigureAwait(false);
            }

            var fit = await FitAsync(entry!, request, cancellationToken).ConfigureAwait(false);
            if (fit == Fit.Fits)
            {
                lock (_sync)
                    entry!.LastUsed = ++_clock;
                return entry!.Schema;
            }
            if (fit == Fit.Changed && changed is null)
            {
                changed = entry;
                continue;
            }
            return await CompileDirectAsync(request, hasPlace: false, wait, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// <see cref="GetAsync"/> for a caller that cannot wait asynchronously. It can block the
    /// calling thread for the wait, the checks and the compilation, so it is for hosts whose gate
    /// and sources answer at once or that may block a thread.
    /// </summary>
    /// <remarks>
    /// The gate and the sources can still be called on another thread. The caller must not hold a
    /// lock that they need. Where many threads are blocked, other work can be delayed, also the
    /// work that they wait for.
    /// </remarks>
    public CompiledSchema Get(IEnumerable<Uri> roots, ISchemaAccessGate gate,
        IEnumerable<SchemaSource>? sources = null, SchemaCompileOptions? options = null)
    {
        var pending = GetAsync(roots, gate, sources, options, CancellationToken.None);
        return pending.IsCompletedSuccessfully ? pending.Result : pending.AsTask().GetAwaiter().GetResult();
    }

    /// <summary>
    /// Forgets every compiled schema that has the document <paramref name="uri"/> anywhere in its
    /// closure. A host calls this when it knows a document has changed, been replaced or been
    /// removed, and does not want to wait for the next check. A compilation already in progress
    /// may have read the document before this call, and is kept as usual, also one that is to
    /// replace a schema this forgets. A relative URI names no document, so nothing is forgotten.
    /// </summary>
    public void Invalidate(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri)
            return;
        var name = uri.AbsoluteUri;
        lock (_sync)
        {
            foreach (var key in _entries
                .Where(e => Array.Exists(e.Value.Documents, d => d.Key == name))
                .Select(e => e.Key).ToArray())
                _entries.Remove(key);
        }
    }

    /// <summary>
    /// Forgets every compiled schema. A compilation in progress goes on, and still counts against
    /// the limit, but its result is not kept. A request that was already waiting for it may use it.
    /// </summary>
    public void Clear()
    {
        lock (_sync)
        {
            _entries.Clear();
            _flights.Clear();
        }
    }

    private static Dictionary<string, SchemaSource> SourcesByUri(SchemaSource[] sources)
    {
        var byUri = new Dictionary<string, SchemaSource>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            ArgumentNullException.ThrowIfNull(source);
            if (!byUri.TryAdd(source.Uri.AbsoluteUri, source))
                throw new ArgumentException($"Two schema sources are named '{source.Uri.AbsoluteUri}'.", nameof(sources));
        }
        return byUri;
    }

    /// <summary>
    /// What a schema is found by. Each text follows its length, and one that may be null is a
    /// hyphen when it is, so different values never give the same key. The URIs of the sources
    /// are in it as a hash of them in order, and their versions are not.
    /// </summary>
    internal static string KeyOf(Uri[] requested, string? gateIdentity, IReadOnlyCollection<string> sourceUris,
        SchemaCompileOptions options)
    {
        var key = new StringBuilder();
        void Text(string text)
            => key.Append(text.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(text);
        void Number(long value) => Text(value.ToString(CultureInfo.InvariantCulture));
        void Optional(string? text)
        {
            if (text is null)
                key.Append('-');
            else
                Text(text);
        }

        Text("2");
        Number(requested.Length);
        foreach (var root in requested)
            Text(root.AbsoluteUri);
        Optional(gateIdentity);
        Number(options.MaxDocumentBytes);
        Number(options.MaxTotalBytes);
        Number(options.MaxDocuments);
        Text(options.Xsd11Compatibility ? "1" : "0");
        Optional(options.PatternMatchTimeout?.Ticks.ToString(CultureInfo.InvariantCulture));
        Optional(options.Catalog?.Identity);
        Number(sourceUris.Count);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        SchemaHash.Append(hash, sourceUris.Count);
        foreach (var uri in sourceUris.Order(StringComparer.Ordinal))
            SchemaHash.Append(hash, uri);
        Text(Convert.ToHexString(hash.GetHashAndReset()));
        return key.ToString();
    }

    /// <summary>Compiles for every request that joins <paramref name="flight"/>, and keeps the result.</summary>
    private async Task<CompiledSchema> RunFlightAsync(string key, Flight flight, Waiter? queued, Request request,
        WaitBudget wait, CancellationToken cancellationToken)
    {
        Entry? entry = null;
        try
        {
            if (queued is not null)
                await WaitForPermitAsync(queued, wait, cancellationToken).ConfigureAwait(false);
            CompiledSchema schema;
            try
            {
                var started = _time.GetTimestamp();
                schema = await CompileAsync(request, cancellationToken).ConfigureAwait(false);
                if (Entry.TryCreate(schema) is { } made)
                {
                    // The gate has just admitted every document that no source supplied.
                    var admission = made.AdmissionOf(request.Gate);
                    admission.TryAdmit(admission.Begin(), started);
                    entry = made;
                }
            }
            finally
            {
                Release();
            }
            return schema;
        }
        finally
        {
            // With no entry, the waiting requests learn only that there is nothing to share.
            Complete(key, flight, entry);
        }
    }

    private void Complete(string key, Flight flight, Entry? entry)
    {
        lock (_sync)
        {
            // Clear detaches a flight; its result is then not kept. Only the one current flight
            // for a key adds an entry for it. So what its result replaces is the entry that had
            // changed when it started, or nothing, where that has been removed meanwhile.
            if (_flights.TryGetValue(key, out var current) && ReferenceEquals(current, flight))
            {
                _flights.Remove(key);
                if (entry is not null)
                {
                    entry.LastUsed = ++_clock;
                    _entries[key] = entry;
                    Trim();
                }
            }
        }
        flight.Completion.SetResult(entry);
    }

    /// <summary>Compiles for this request alone. The result is not kept.</summary>
    private async Task<CompiledSchema> CompileDirectAsync(Request request, bool hasPlace, WaitBudget wait,
        CancellationToken cancellationToken)
    {
        Waiter? queued;
        lock (_sync)
        {
            if (!TryEnter(hasPlace, out queued))
                throw new SchemaCacheBusyException();
        }
        if (queued is not null)
            await WaitForPermitAsync(queued, wait, cancellationToken).ConfigureAwait(false);
        try
        {
            return await CompileAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Release();
        }
    }

    private ValueTask<CompiledSchema> CompileAsync(Request request, CancellationToken cancellationToken)
        => _compile(request.Roots, request.Gate, request.Sources, request.Options, cancellationToken);

    /// <summary>
    /// Takes a permit, or a place in the queue (<paramref name="queued"/>). False when there is
    /// room for neither, which cannot be so for a request that already has a waiting place: the
    /// place goes with it. Call under the lock.
    /// </summary>
    private bool TryEnter(bool hasPlace, out Waiter? queued)
    {
        queued = null;
        if (_active < _options.MaxConcurrentCompilations && _queue.Count == 0)
        {
            _active++;
            if (hasPlace)
                _waiting--;
            return true;
        }
        if (!hasPlace)
        {
            if (_waiting >= _options.MaxWaitingRequests)
                return false;
            _waiting++;
        }
        queued = new Waiter();
        queued.Node = _queue.AddLast(queued);
        return true;
    }

    /// <summary>Gives a permit back: to the request that has queued longest, if there is one.</summary>
    private void Release()
    {
        Waiter? next = null;
        lock (_sync)
        {
            if (_queue.First is { } first)
            {
                next = first.Value;
                _queue.RemoveFirst();
                next.Node = null;
                _waiting--;
            }
            else
            {
                _active--;
            }
        }
        next?.Granted.SetResult();
    }

    /// <summary>Takes a request out of the queue. False when it already has its permit.</summary>
    private bool Withdraw(Waiter waiter)
    {
        lock (_sync)
        {
            if (waiter.Node is not { } node)
                return false;
            _queue.Remove(node);
            waiter.Node = null;
            _waiting--;
            return true;
        }
    }

    private async Task WaitForPermitAsync(Waiter waiter, WaitBudget wait, CancellationToken cancellationToken)
    {
        try
        {
            await WaitAsync(waiter.Granted.Task, wait, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // If the permit came first, it is ours and the request goes on.
            if (Withdraw(waiter))
                throw new SchemaCacheBusyException();
        }
        catch
        {
            if (!Withdraw(waiter))
                Release();
            throw;
        }
    }

    /// <summary>
    /// Waits for another request's compilation. Null when it ended with nothing to share; the
    /// request then still has its waiting place. In every other case the place is given up.
    /// </summary>
    private async Task<Entry?> JoinAsync(Flight flight, WaitBudget wait, CancellationToken cancellationToken)
    {
        var keepsPlace = false;
        try
        {
            await WaitAsync(flight.Completion.Task, wait, cancellationToken).ConfigureAwait(false);
            var entry = await flight.Completion.Task.ConfigureAwait(false);
            keepsPlace = entry is null;
            return entry;
        }
        catch (TimeoutException)
        {
            throw new SchemaCacheBusyException();
        }
        finally
        {
            if (!keepsPlace)
            {
                lock (_sync)
                    _waiting--;
            }
        }
    }

    /// <summary>Waits for at most what is left of <paramref name="wait"/>, and takes the time off it.</summary>
    private async Task WaitAsync(Task task, WaitBudget wait, CancellationToken cancellationToken)
    {
        var started = _time.GetTimestamp();
        try
        {
            await task.WaitAsync(wait.Left, _time, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            var left = wait.Left - _time.GetElapsedTime(started);
            wait.Left = left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    private enum Fit
    {
        /// <summary>The request may have the schema.</summary>
        Fits,

        /// <summary>A document has another version for this request. Others may still fit.</summary>
        Changed,

        /// <summary>The request cannot have this schema; others still can.</summary>
        NotForThisRequest,
    }

    /// <summary>
    /// Whether each document has the same origin and version for this request, and its gate object
    /// has admitted those a gate opened, now or by an admission that may still be used again.
    /// </summary>
    /// <remarks>
    /// What is asked of the gate about a document that is not a root is in the words of the
    /// document that refers to it, as that was when the entry was made. Those are this request's
    /// words too only where it has that same version. So all that the request supplies is compared
    /// first, the gate is asked about a document only after the one that refers to it (see
    /// <see cref="Entry.TryCreate"/>), and the check ends at the first other version.
    /// </remarks>
    private async ValueTask<Fit> FitAsync(Entry entry, Request request, CancellationToken cancellationToken)
    {
        // What the request supplies is compared every time. A document has to come from where it
        // came from when it was compiled: a gate's version is never compared with a source's.
        var changed = false;
        var asksGate = false;
        foreach (var document in entry.Documents)
        {
            var supplied = request.SourcesByUri.TryGetValue(document.Key, out var source);
            if (supplied != document.FromSource)
                return Fit.NotForThisRequest;
            if (!supplied)
                asksGate = true;
            else if (source!.Version != document.Version)
                changed = true;
        }
        if (changed)
            return Fit.Changed;
        if (!asksGate)
            return Fit.Fits;

        // What the gate reads is asked about once per interval for each gate object. Every request
        // that gets here needs the gate for the same documents, so one record covers them all.
        // Reading it once decides whether the admission still holds.
        var admission = entry.AdmissionOf(request.Gate);
        if (admission.Since is { } since && !Due(since))
            return Fit.Fits;

        // The gate has no part in this, so a failure here is not an answer of the gate's.
        var roots = request.RootRequests(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        var order = admission.Begin();
        var started = _time.GetTimestamp();
        try
        {
            foreach (var document in entry.Documents)
            {
                if (document.FromSource)
                    continue;
                // A root is asked for in this request's words, never in another request's.
                if (!roots.TryGetValue(document.Key, out var asked))
                {
                    asked = document.Request!.Value;
                    if (asked.IsRoot)
                        return Fit.NotForThisRequest;
                }
                var version = await request.Gate.GetVersionAsync(asked, cancellationToken).ConfigureAwait(false);
                if (version is null)
                {
                    admission.Refuse();
                    return Fit.NotForThisRequest;
                }
                // Nothing after it may be asked, and no admission is kept.
                if (version != document.Version)
                    return Fit.Changed;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            admission.Refuse();
            throw;
        }
        // A refusal that came while this check ran is the newer answer.
        return admission.TryAdmit(order, started) ? Fit.Fits : Fit.NotForThisRequest;
    }

    private bool Due(long since)
    {
        if (_options.CheckInterval == Timeout.InfiniteTimeSpan)
            return false;
        return _options.CheckInterval == TimeSpan.Zero || _time.GetElapsedTime(since) >= _options.CheckInterval;
    }

    /// <summary>Drops the least recently used schemas over the limit. Call under the lock.</summary>
    private void Trim()
    {
        while (_entries.Count > _options.MaxEntries)
            _entries.Remove(_entries.MinBy(e => e.Value.LastUsed).Key);
    }

    /// <summary>One request, with its own copies of what the caller gave.</summary>
    private sealed class Request(Uri[] roots, Uri[] requested, ISchemaAccessGate gate, SchemaSource[] sources,
        Dictionary<string, SchemaSource> sourcesByUri, SchemaCompileOptions options)
    {
        private Dictionary<string, SchemaDocumentRequest>? _rootRequests;

        public Uri[] Roots { get; } = roots;
        public ISchemaAccessGate Gate { get; } = gate;
        public SchemaSource[] Sources { get; } = sources;
        public Dictionary<string, SchemaSource> SourcesByUri { get; } = sourcesByUri;
        public SchemaCompileOptions Options { get; } = options;

        /// <summary>
        /// What this request asks its own gate for each root, by the document's absolute URI. It
        /// is worked out once, when it is first needed, and no other request is given it.
        /// </summary>
        public Dictionary<string, SchemaDocumentRequest> RootRequests(CancellationToken cancellationToken)
            => _rootRequests ??= SchemaCompiler.RootRequests(Roots, requested, Options, cancellationToken).Distinct
                .ToDictionary(r => r.Uri.AbsoluteUri, r => r.Own, StringComparer.Ordinal);
    }

    /// <summary>How much longer one request may wait, over all its waits.</summary>
    private sealed class WaitBudget(TimeSpan left)
    {
        public TimeSpan Left { get; set; } = left;
    }

    /// <summary>
    /// One compilation that requests share. It ends with the entry, or with null when there is
    /// nothing to share. It never carries an exception.
    /// </summary>
    private sealed class Flight
    {
        public TaskCompletionSource<Entry?> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Waiter
    {
        public TaskCompletionSource Granted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Its place in the queue; null once it has its permit or has left. Guarded by the lock.</summary>
        public LinkedListNode<Waiter>? Node { get; set; }
    }

    /// <summary>One document of an entry. <paramref name="Request"/> is set where the gate opened it.</summary>
    private sealed record EntryDocument(string Key, string Version, bool FromSource, SchemaDocumentRequest? Request);

    private sealed class Entry
    {
        private readonly ConditionalWeakTable<ISchemaAccessGate, Admission> _admissions = new();

        private Entry(CompiledSchema schema, EntryDocument[] documents)
        {
            Schema = schema;
            Documents = documents;
        }

        public CompiledSchema Schema { get; }

        /// <summary>What every check goes by: a copy, and not the lists of the schema. It does not change.</summary>
        public EntryDocument[] Documents { get; }

        /// <summary>Guarded by the cache's lock.</summary>
        public long LastUsed { get; set; }

        /// <summary>
        /// An entry, or null where it is not recorded how each document was read, or where one
        /// that the gate opened does not come after the document that refers to it. Such a schema
        /// is not shared. <see cref="FitAsync"/> goes by that order.
        /// </summary>
        public static Entry? TryCreate(CompiledSchema schema)
        {
            if (schema.SourceDocuments is not { } sourceDocuments)
                return null;
            var earlier = new HashSet<string>(StringComparer.Ordinal);
            var documents = new EntryDocument[schema.Documents.Count];
            for (var i = 0; i < documents.Length; i++)
            {
                var (uri, version) = schema.Documents[i];
                var key = uri.AbsoluteUri;
                SchemaDocumentRequest? request = null;
                var fromSource = sourceDocuments.Contains(key);
                if (!fromSource)
                {
                    if (!schema.Requests.TryGetValue(key, out var asked) || asked.Uri.AbsoluteUri != key)
                        return null;
                    if (asked.Referrer is { } referrer && !earlier.Contains(referrer.AbsoluteUri))
                        return null;
                    request = asked;
                }
                earlier.Add(key);
                documents[i] = new EntryDocument(key, version, fromSource, request);
            }
            return new Entry(schema, documents);
        }

        /// <summary>What this gate object has said. Gates are not kept alive by it.</summary>
        public Admission AdmissionOf(ISchemaAccessGate gate) => _admissions.GetValue(gate, static _ => new Admission());
    }

    /// <summary>
    /// One gate object's answers about one entry: for every document that no source supplied, and
    /// never for some of them. Answers are ordered, so that an older one does not undo a refusal.
    /// </summary>
    private sealed class Admission
    {
        private readonly object _sync = new();
        private long _order;
        private long _refused;
        private long _admitted;
        private long? _since;

        /// <summary>When the check or compilation that admitted the documents began; null when none holds.</summary>
        public long? Since
        {
            get { lock (_sync) return _since; }
        }

        /// <summary>Starts a check and gives its place in the order.</summary>
        public long Begin()
        {
            lock (_sync)
                return ++_order;
        }

        public void Refuse()
        {
            lock (_sync)
            {
                _refused = ++_order;
                _since = null;
            }
        }

        /// <summary>Records that the gate admitted every document. False when it has refused since the check began.</summary>
        public bool TryAdmit(long order, long since)
        {
            lock (_sync)
            {
                if (order < _refused)
                    return false;
                if (order > _admitted)
                {
                    _admitted = order;
                    _since = since;
                }
                return true;
            }
        }
    }
}
