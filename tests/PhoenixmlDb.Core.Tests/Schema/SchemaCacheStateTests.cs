using System.Xml.Schema;
using PhoenixmlDb.Core.Schema;
using Xunit;

#pragma warning disable CA2007 // xUnit runs tests without a synchronization context

namespace PhoenixmlDb.Core.Tests.Schema;

/// <summary>
/// What <see cref="SchemaCache"/> decides by itself: which request may have a schema, what is
/// shared, and the limits. The compiler is replaced, so no schema is read or compiled.
/// </summary>
[Collection(DeadlineTests.Name)]
public sealed class SchemaCacheStateTests
{
    private static readonly Uri Root = new("mem://cache/root");
    private static readonly Uri Part = new("mem://cache/part");
    private static readonly Uri Other = new("mem://cache/other");
    private static readonly Uri Third = new("mem://cache/third");
    private static readonly TimeSpan SafeEnd = TimeSpan.FromSeconds(10);

    private static Task<CompiledSchema> Done(Task<CompiledSchema> task) => task.WaitAsync(SafeEnd);

    private static Task<CompiledSchema> Done(ValueTask<CompiledSchema> task) => task.AsTask().WaitAsync(SafeEnd);

    private static TaskCompletionSource Held() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task Until(Func<bool> reached)
    {
        using var end = new CancellationTokenSource(SafeEnd);
        while (!reached())
        {
            end.Token.ThrowIfCancellationRequested();
            await Task.Yield();
        }
    }

    private static SchemaSource Source(Uri uri, string text = "one") => SchemaSource.FromText(text, uri);

    private static SchemaCache Cache(FakeCompiler compiler, ManualTime? time = null, TimeSpan? interval = null,
        int active = 4, int waiting = 256, int max = 256)
        => new(new SchemaCacheOptions
        {
            CheckInterval = interval ?? TimeSpan.FromSeconds(30),
            MaxEntries = max,
            MaxConcurrentCompilations = active,
            MaxWaitingRequests = waiting,
            TimeProvider = time,
        }, compiler.CompileAsync);

    private static FakeGate Admits(params Uri[] uris)
    {
        var gate = new FakeGate();
        foreach (var uri in uris)
            gate.Versions[uri.AbsoluteUri] = "1";
        return gate;
    }

    private sealed class FakeGate : ISchemaAccessGate
    {
        public Dictionary<string, string> Versions { get; } = new(StringComparer.Ordinal);
        public List<SchemaDocumentRequest> Asked { get; } = [];
        public Func<SchemaDocumentRequest, ValueTask<string?>>? Answer { get; set; }
        public string Identity => "fake";

        public ValueTask<SchemaDocumentContent?> OpenAsync(SchemaDocumentRequest request, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public ValueTask<string?> GetVersionAsync(SchemaDocumentRequest request, CancellationToken cancellationToken)
        {
            Asked.Add(request);
            return Answer is { } answer ? answer(request) : new(Versions.GetValueOrDefault(request.Uri.AbsoluteUri));
        }
    }

    /// <summary>Each schema is its root and <see cref="Part"/>, from a source or from a <see cref="FakeGate"/>.</summary>
    private sealed class FakeCompiler
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public bool RecordsOrigins { get; set; } = true;

        /// <summary>What it says the sources supplied, where that is not what they did.</summary>
        public HashSet<string>? ClaimedSupplied { get; set; }

        /// <summary>The documents of the schema a call makes, in order. Where it gives null, they are the usual two.</summary>
        public Func<int, SchemaDocumentRequest[]?>? Asks { get; set; }

        public Func<int, CancellationToken, Task>? Before { get; set; }
        public List<Uri> Started { get; } = [];

        public async ValueTask<CompiledSchema> CompileAsync(Uri[] roots, ISchemaAccessGate gate, SchemaSource[] sources,
            SchemaCompileOptions options, CancellationToken cancellationToken)
        {
            lock (Started)
                Started.Add(roots[0]);
            var call = Interlocked.Increment(ref _calls);
            if (Before is { } before)
                await before(call, cancellationToken);

            var documents = new List<SchemaDocumentVersion>();
            var requests = new Dictionary<string, SchemaDocumentRequest>(StringComparer.Ordinal);
            var supplied = new HashSet<string>(StringComparer.Ordinal);
            var asked = Asks?.Invoke(call)
                ?? new SchemaDocumentRequest[] { new(roots[0], roots[0].OriginalString, null), new(Part, "part", roots[0]) };
            foreach (var request in asked)
            {
                var uri = request.Uri.AbsoluteUri;
                if (requests.ContainsKey(uri))
                    continue; // as in the compiler, each document is read once, as a root where it is one
                var source = sources.FirstOrDefault(s => s.Uri.AbsoluteUri == uri);
                var version = source?.Version
                    ?? (gate as FakeGate)?.Versions.GetValueOrDefault(uri)
                    ?? throw new InvalidOperationException("not admitted");
                if (source is not null)
                    supplied.Add(uri);
                documents.Add(new SchemaDocumentVersion(request.Uri, version));
                requests[uri] = request;
            }
            return new CompiledSchema(new XmlSchemaSet(), roots, documents, [], gate.Identity, requests)
            {
                SourceDocuments = RecordsOrigins ? ClaimedSupplied ?? supplied : null,
            };
        }
    }

    /// <summary>A clock, with timers, that moves only when a test moves it.</summary>
    private sealed class ManualTime : TimeProvider
    {
        private readonly object _sync = new();
        private readonly List<ManualTimer> _timers = [];
        private long _now;
        private int _created;

        public int TimersCreated => Volatile.Read(ref _created);
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _now);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state);
            timer.Change(dueTime, period);
            lock (_sync)
                _timers.Add(timer);
            Interlocked.Increment(ref _created);
            return timer;
        }

        public void Advance(TimeSpan by)
        {
            var now = Interlocked.Add(ref _now, by.Ticks);
            ManualTimer[] timers;
            lock (_sync)
                timers = _timers.ToArray();
            foreach (var timer in timers)
                timer.FireIfDue(now);
        }

        private sealed class ManualTimer(ManualTime time, TimerCallback callback, object? state) : ITimer
        {
            private long _due = long.MaxValue;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Interlocked.Exchange(ref _due,
                    dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : time.GetTimestamp() + dueTime.Ticks);
                return true;
            }

            public void FireIfDue(long now)
            {
                var due = Interlocked.Read(ref _due);
                if (due <= now && Interlocked.CompareExchange(ref _due, long.MaxValue, due) == due)
                    callback(state);
            }

            public void Dispose() => Interlocked.Exchange(ref _due, long.MaxValue);

            public ValueTask DisposeAsync()
            {
                Dispose();
                return default;
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_supplied_document_is_not_an_admission_by_the_gate(bool suppliedOnly)
    {
        ISchemaAccessGate gate = suppliedOnly ? SchemaAccessGate.SuppliedOnly : new FakeGate();
        var compiler = new FakeCompiler();
        var cache = Cache(compiler, interval: Timeout.InfiniteTimeSpan);
        var first = await Done(cache.GetAsync([Root], gate, [Source(Root), Source(Part)]));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Done(cache.GetAsync([Root], gate)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Done(cache.GetAsync([Root], gate, [Source(Root)])));

        // Sources made again from the same text are the same documents.
        Assert.Same(first, await Done(cache.GetAsync([Root], gate, [Source(Root), Source(Part)])));
        Assert.Equal(3, compiler.Calls);
    }

    [Fact]
    public async Task A_document_from_another_origin_is_neither_reused_nor_replaced()
    {
        var compiler = new FakeCompiler();
        var cache = Cache(compiler);
        var gate = Admits(Root, Part);
        var first = await Done(cache.GetAsync([Root], gate));
        // The gate gives the very version the source has. They still are not the same document.
        gate.Versions[Part.AbsoluteUri] = Source(Part).Version;

        Assert.NotSame(first, await Done(cache.GetAsync([Root], gate, [Source(Part)])));

        Assert.Same(first, await Done(cache.GetAsync([Root], gate)));
        Assert.Equal(2, cache.Count);
        Assert.Equal(2, compiler.Calls);
    }

    [Fact]
    public async Task A_gate_is_not_asked_to_vouch_for_a_supplied_document()
    {
        var compiler = new FakeCompiler();
        var cache = Cache(compiler, interval: TimeSpan.Zero);
        await Done(cache.GetAsync([Root], new FakeGate(), [Source(Root), Source(Part)]));
        var gate = Admits(Root, Part);
        gate.Versions[Root.AbsoluteUri] = Source(Root).Version;
        gate.Versions[Part.AbsoluteUri] = Source(Part).Version;

        await Done(cache.GetAsync([Root], gate));

        Assert.Empty(gate.Asked);
        Assert.Equal(2, compiler.Calls);
    }

    /// <summary>The sources are part of what a schema is found by. This is the check that stays if they were not.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_schema_whose_origins_do_not_fit_the_request_is_not_reused(bool supplied)
    {
        var compiler = new FakeCompiler
        {
            ClaimedSupplied = supplied ? new HashSet<string>(StringComparer.Ordinal) : [Part.AbsoluteUri],
        };
        var cache = Cache(compiler, interval: Timeout.InfiniteTimeSpan);
        var gate = Admits(Root, Part);
        SchemaSource[] sources = supplied ? [Source(Part)] : [];
        var first = await Done(cache.GetAsync([Root], gate, sources));

        Assert.NotSame(first, await Done(cache.GetAsync([Root], gate, sources)));

        Assert.Equal(2, compiler.Calls);
        Assert.Empty(gate.Asked);
    }

    [Fact]
    public async Task A_source_outside_the_schema_is_part_of_what_it_is_found_by()
    {
        var compiler = new FakeCompiler();
        var cache = Cache(compiler);
        var gate = Admits(Root, Part);
        var first = await Done(cache.GetAsync([Root], gate));

        var second = await Done(cache.GetAsync([Root], gate, [Source(Other)]));

        Assert.NotSame(first, second);
        Assert.Same(second, await Done(cache.GetAsync([Root], gate, [Source(Other, "two")])));
        Assert.Equal(2, cache.Count);
    }

    [Fact]
    public async Task The_order_and_number_of_the_roots_are_part_of_what_a_schema_is_found_by()
    {
        var compiler = new FakeCompiler();
        var cache = Cache(compiler);
        var gate = Admits(Root, Part, Other);
        Uri[][] requests = [[Root], [Root, Root], [Root, Other], [Other, Root]];
        foreach (var roots in requests)
            Assert.Same(await Done(cache.GetAsync(roots, gate)), await Done(cache.GetAsync(roots, gate)));
        Assert.Equal(requests.Length, cache.Count);
        Assert.Equal(requests.Length, compiler.Calls);
    }

    [Fact]
    public void Different_values_never_give_the_same_key()
    {
        var one = new Uri("mem://k/1");
        var two = new Uri("mem://k/2");
        var options = SchemaCompileOptions.Default;
        string[] keys =
        [
            SchemaCache.KeyOf([one], null, [], options),
            SchemaCache.KeyOf([one], "", [], options),
            SchemaCache.KeyOf([one], "-", [], options),
            SchemaCache.KeyOf([one], "0:", [], options),
            SchemaCache.KeyOf([one], "\n", [], options),
            SchemaCache.KeyOf([one], "9:" + two.AbsoluteUri, [], options),
            SchemaCache.KeyOf([one, two], "", [], options),
            SchemaCache.KeyOf([two, one], "", [], options),
            SchemaCache.KeyOf([one, one], "", [], options),
            SchemaCache.KeyOf([one], "", ["a"], options),
            SchemaCache.KeyOf([one], "", ["a", "b"], options),
            SchemaCache.KeyOf([one], "", ["ab"], options),
            SchemaCache.KeyOf([one], "", [], options with { MaxDocumentBytes = -1 }),
            SchemaCache.KeyOf([one], "", [], options with { MaxTotalBytes = -1 }),
            SchemaCache.KeyOf([one], "", [], options with { MaxDocuments = -1 }),
            SchemaCache.KeyOf([one], "", [], options with { Xsd11Compatibility = false }),
            SchemaCache.KeyOf([one], "", [], options with { PatternMatchTimeout = TimeSpan.FromTicks(1) }),
            SchemaCache.KeyOf([one], "", [], options with { Catalog = XmlCatalog.Empty }),
        ];
        Assert.Equal(keys.Length, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(SchemaCache.KeyOf([one], "", ["a", "b"], options), SchemaCache.KeyOf([one], "", ["b", "a"], options));
    }

    // ── a document that has another version ──

    private static readonly SchemaDocumentRequest AsksRoot = new(Root, "mem://cache/root", null);
    private static readonly SchemaDocumentRequest AsksPart = new(Part, "part", Root);
    private static readonly SchemaDocumentRequest AsksOther = new(Other, "what the first version of part says", Part);

    /// <summary>The first schema has a third document, which its second one refers to. Later schemas do not.</summary>
    private static FakeCompiler ThreeThenTwo() => new() { Asks = call => call == 1 ? [AsksRoot, AsksPart, AsksOther] : null };

    /// <summary>All that a gate is told is compared, and the text of each URI.</summary>
    private static void AssertAsked(FakeGate gate, params SchemaDocumentRequest[] expected)
    {
        static (string, string, string?) Text(SchemaDocumentRequest request)
            => (request.Uri.OriginalString, request.Location, request.Referrer?.OriginalString);
        Assert.Equal(expected.Select(Text), gate.Asked.Select(Text));
    }

    [Theory]
    [InlineData("new gate", true)]
    [InlineData("new gate", false)]
    [InlineData("expired", true)]
    [InlineData("expired", false)]
    [InlineData("zero interval", true)]
    [InlineData("zero interval", false)]
    public async Task Nothing_is_asked_after_the_first_other_version(string when, bool root)
    {
        var time = new ManualTime();
        var compiler = ThreeThenTwo();
        var cache = Cache(compiler, time, when == "zero interval" ? TimeSpan.Zero : null);
        var gate = Admits(Root, Part, Other);
        var first = await Done(cache.GetAsync([Root], gate));
        if (when == "new gate")
            gate = Admits(Root, Part, Other);
        else if (when == "expired")
            time.Advance(TimeSpan.FromSeconds(30));
        gate.Versions[(root ? Root : Part).AbsoluteUri] = "2";

        var second = await Done(cache.GetAsync([Root], gate));

        if (root)
            AssertAsked(gate, AsksRoot);
        else
            AssertAsked(gate, AsksRoot, AsksPart);
        Assert.NotSame(first, second);
        Assert.Equal(2, compiler.Calls);
        Assert.Equal(1, cache.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Nothing_is_asked_after_the_first_other_version_of_a_shared_result(bool root)
    {
        var held = Held();
        var compiler = ThreeThenTwo();
        compiler.Before = (call, _) => call == 1 ? held.Task : Task.CompletedTask;
        var cache = Cache(compiler);
        var owner = cache.GetAsync([Root], Admits(Root, Part, Other)).AsTask();
        var gate = Admits(Root, Part, Other);
        gate.Versions[(root ? Root : Part).AbsoluteUri] = "2";
        var joined = cache.GetAsync([Root], gate).AsTask();
        Assert.Equal(1, cache.WaitingRequests);

        held.SetResult();

        var first = await Done(owner);
        var second = await Done(joined);
        if (root)
            AssertAsked(gate, AsksRoot);
        else
            AssertAsked(gate, AsksRoot, AsksPart);
        Assert.NotSame(first, second);
        Assert.Equal(2, compiler.Calls);
        Assert.Equal(0, cache.WaitingRequests);
        Assert.Equal(0, cache.ActiveCompilations);
    }

    [Theory]
    [InlineData("new gate")]
    [InlineData("expired")]
    [InlineData("zero interval")]
    public async Task No_gate_is_asked_where_a_supplied_document_has_another_version(string when)
    {
        var time = new ManualTime();
        var compiler = ThreeThenTwo();
        var cache = Cache(compiler, time, when == "zero interval" ? TimeSpan.Zero : null);
        var gate = Admits(Part, Other);
        var first = await Done(cache.GetAsync([Root], gate, [Source(Root)]));
        if (when == "new gate")
            gate = Admits(Part, Other);
        else if (when == "expired")
            time.Advance(TimeSpan.FromSeconds(30));

        var second = await Done(cache.GetAsync([Root], gate, [Source(Root, "two")]));

        AssertAsked(gate);
        Assert.NotSame(first, second);
        Assert.Equal(2, compiler.Calls);
        Assert.Equal(1, cache.Count);
    }

    /// <summary>It is asked only where this request has the version of the document that says so.</summary>
    [Fact]
    public async Task A_later_document_is_asked_for_where_the_earlier_ones_have_the_same_version()
    {
        var compiler = ThreeThenTwo();
        var cache = Cache(compiler);
        var first = await Done(cache.GetAsync([Root], Admits(Root, Part, Other)));
        var gate = Admits(Root, Part, Other);

        Assert.Same(first, await Done(cache.GetAsync([Root], gate)));

        AssertAsked(gate, AsksRoot, AsksPart, AsksOther);
    }

    [Fact]
    public async Task A_schema_is_not_shared_where_a_document_comes_before_the_one_that_refers_to_it()
    {
        var compiler = new FakeCompiler { Asks = _ => [AsksRoot, AsksOther, AsksPart] };
        var cache = Cache(compiler);
        var gate = Admits(Root, Part, Other);
        await Done(cache.GetAsync([Root], gate));
        await Done(cache.GetAsync([Root], gate));
        Assert.Equal(2, compiler.Calls);
        Assert.Equal(0, cache.Count);
        AssertAsked(gate);
    }

    private static FakeGate AdmitsSecond()
    {
        var gate = Admits(Root, Part);
        gate.Versions[Root.AbsoluteUri] = "2";
        return gate;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_schema_stays_where_what_would_replace_it_fails_or_cannot_be_shared(bool fails)
    {
        var failure = new InvalidOperationException("the replacement");
        var compiler = new FakeCompiler();
        var cache = Cache(compiler);
        var gate = Admits(Root, Part);
        var first = await Done(cache.GetAsync([Root], gate));
        compiler.RecordsOrigins = false;
        if (fails)
        {
            compiler.Before = (_, _) => throw failure;
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(
                () => Done(cache.GetAsync([Root], AdmitsSecond()))));
            compiler.Before = null;
        }
        else
        {
            Assert.NotSame(first, await Done(cache.GetAsync([Root], AdmitsSecond())));
        }

        Assert.Same(first, await Done(cache.GetAsync([Root], gate)));
        Assert.Same(first, await Done(cache.GetAsync([Root], Admits(Root, Part))));
        Assert.Equal(2, compiler.Calls);
        Assert.Equal(1, cache.Count);
        Assert.Equal(0, cache.ActiveCompilations);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Requests_share_a_replacement_and_the_schema_stays_for_others_until_it_succeeds(bool succeeds)
    {
        var held = Held();
        var compiler = new FakeCompiler { Before = (call, _) => call == 2 ? held.Task : Task.CompletedTask };
        var cache = Cache(compiler);
        var gate = Admits(Root, Part);
        var first = await Done(cache.GetAsync([Root], gate));
        var owner = cache.GetAsync([Root], AdmitsSecond()).AsTask();
        var joined = cache.GetAsync([Root], AdmitsSecond()).AsTask();
        Assert.Equal(1, cache.ActiveCompilations);
        Assert.Equal(1, cache.WaitingRequests);
        Assert.Same(first, await Done(cache.GetAsync([Root], gate)));
        Assert.Equal(2, compiler.Calls);

        if (succeeds)
        {
            held.SetResult();
            var second = await Done(owner);
            Assert.Same(second, await Done(joined));
            Assert.NotSame(first, second);
            Assert.Same(second, await Done(cache.GetAsync([Root], AdmitsSecond())));
            Assert.Equal(2, compiler.Calls);
        }
        else
        {
            held.SetException(new InvalidOperationException("the replacement"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Done(owner));
            // It compiles for itself, and that is not kept.
            Assert.NotSame(first, await Done(joined));
            Assert.Same(first, await Done(cache.GetAsync([Root], gate)));
            Assert.Equal(3, compiler.Calls);
        }
        Assert.Equal(1, cache.Count);
        Assert.Equal(0, cache.WaitingRequests);
        Assert.Equal(0, cache.ActiveCompilations);
    }

    [Fact]
    public async Task A_request_whose_shared_replacement_has_changed_too_compiles_for_itself()
    {
        var held = Held();
        var compiler = new FakeCompiler { Before = (call, _) => call == 2 ? held.Task : Task.CompletedTask };
        var cache = Cache(compiler);
        await Done(cache.GetAsync([Root], Admits(Root, Part)));
        var owner = cache.GetAsync([Root], AdmitsSecond()).AsTask();
        var third = AdmitsSecond();
        third.Versions[Root.AbsoluteUri] = "3";
        var joined = cache.GetAsync([Root], third).AsTask();
        Assert.Equal(1, cache.WaitingRequests);

        held.SetResult();

        var second = await Done(owner);
        Assert.NotSame(second, await Done(joined));
        AssertAsked(third, AsksRoot, AsksRoot);
        Assert.Equal(3, compiler.Calls);
        Assert.Same(second, await Done(cache.GetAsync([Root], AdmitsSecond())));
        Assert.Equal(1, cache.Count);
        Assert.Equal(0, cache.WaitingRequests);
        Assert.Equal(0, cache.ActiveCompilations);
    }

    /// <summary>Clear detaches a compilation. Invalidate does not, as for one that replaces nothing.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_replacement_is_kept_after_invalidate_and_not_after_clear(bool clear)
    {
        var held = Held();
        var compiler = new FakeCompiler { Before = (call, _) => call == 2 ? held.Task : Task.CompletedTask };
        var cache = Cache(compiler);
        await Done(cache.GetAsync([Root], Admits(Root, Part)));
        var owner = cache.GetAsync([Root], AdmitsSecond()).AsTask();
        if (clear)
            cache.Clear();
        else
            cache.Invalidate(Part);
        Assert.Equal(0, cache.Count);

        held.SetResult();

        Assert.NotNull(await Done(owner));
        Assert.Equal(clear ? 0 : 1, cache.Count);
        Assert.Equal(0, cache.ActiveCompilations);
    }

    [Fact]
    public async Task A_schema_that_another_one_took_the_place_of_during_a_check_is_not_replaced_again()
    {
        var compiler = new FakeCompiler();
        var cache = Cache(compiler);
        await Done(cache.GetAsync([Root], Admits(Root, Part)));
        var held = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = AdmitsSecond();
        gate.Answer = _ => new(held.Task);
        var older = cache.GetAsync([Root], gate).AsTask();
        var second = await Done(cache.GetAsync([Root], AdmitsSecond()));

        gate.Answer = null;
        held.SetResult("2");

        Assert.Same(second, await Done(older));
        AssertAsked(gate, AsksRoot, AsksRoot, AsksPart);
        Assert.Equal(2, compiler.Calls);
        Assert.Equal(1, cache.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task A_replacement_is_limited_too_and_the_schema_stays_where_it_does_not_start(int waiting)
    {
        var held = Held();
        var compiler = new FakeCompiler { Before = (call, _) => call == 2 ? held.Task : Task.CompletedTask };
        var cache = Cache(compiler, active: 1, waiting: waiting);
        var gate = Admits(Root, Part, Third);
        var first = await Done(cache.GetAsync([Root], gate));
        var busy = cache.GetAsync([Third], gate).AsTask();
        if (waiting == 0)
        {
            await Assert.ThrowsAsync<SchemaCacheBusyException>(() => Done(cache.GetAsync([Root], AdmitsSecond())));
        }
        else
        {
            using var source = new CancellationTokenSource();
            var queued = cache.GetAsync([Root], AdmitsSecond(), cancellationToken: source.Token).AsTask();
            Assert.Equal(1, cache.QueuedRequests);
            await source.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Done(queued));
        }
        Assert.Equal(0, cache.QueuedRequests);
        Assert.Equal(0, cache.WaitingRequests);
        Assert.Equal(1, cache.ActiveCompilations);
        Assert.Same(first, await Done(cache.GetAsync([Root], gate)));

        held.SetResult();
        await Done(busy);

        // Another request can start one now.
        Assert.NotSame(first, await Done(cache.GetAsync([Root], AdmitsSecond())));
        Assert.Equal(3, compiler.Calls);
        Assert.Equal(2, cache.Count);
        Assert.Equal(0, cache.ActiveCompilations);
    }

    /// <summary>The gate opened the first document, and a source supplied the second one.</summary>
    [Fact]
    public async Task A_gate_is_not_asked_about_a_document_before_a_supplied_one_that_has_another_version()
    {
        var compiler = new FakeCompiler();
        var cache = Cache(compiler);
        var first = await Done(cache.GetAsync([Root], Admits(Root), [Source(Part)]));
        var gate = Admits(Root);

        var second = await Done(cache.GetAsync([Root], gate, [Source(Part, "two")]));

        AssertAsked(gate);
        Assert.NotSame(first, second);
        Assert.Equal(2, compiler.Calls);
        Assert.Equal(1, cache.Count);
    }

    /// <summary>
    /// The first document has another version, and the second one another origin. The requests
    /// cannot have the schema, so each compiles for itself, and they do not share a replacement.
    /// </summary>
    [Fact]
    public async Task Another_origin_counts_before_another_version()
    {
        var held = Held();
        var compiler = new FakeCompiler
        {
            ClaimedSupplied = [Root.AbsoluteUri, Part.AbsoluteUri],
            Before = (call, _) => call == 1 ? Task.CompletedTask : held.Task,
        };
        var cache = Cache(compiler);
        var first = await Done(cache.GetAsync([Root], Admits(Part), [Source(Root)]));
        FakeGate[] gates = [Admits(Part), Admits(Part)];
        var requests = gates.Select(gate => cache.GetAsync([Root], gate, [Source(Root, "two")]).AsTask()).ToArray();

        Assert.Equal(2, cache.ActiveCompilations);
        Assert.Equal(0, cache.WaitingRequests);
        Assert.Equal(3, compiler.Calls);
        held.SetResult();

        foreach (var request in requests)
            Assert.NotSame(first, await Done(request));
        foreach (var gate in gates)
            AssertAsked(gate);
        Assert.Equal(1, cache.Count);
        Assert.Equal(0, cache.ActiveCompilations);
    }

    /// <summary>
    /// A check that is still waiting began before another one admitted the documents. Where its
    /// gate throws, that admission no longer holds. Where its own caller cancels it, it does.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_exception_of_the_gate_ends_an_admission_and_a_cancelled_request_does_not(bool cancelled)
    {
        var time = new ManualTime();
        var compiler = new FakeCompiler();
        var cache = Cache(compiler, time);
        var gate = Admits(Root, Part);
        var first = await Done(cache.GetAsync([Root], gate));
        time.Advance(TimeSpan.FromSeconds(30));
        var held = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var source = new CancellationTokenSource();
        var token = source.Token;
        gate.Answer = _ => new(held.Task.WaitAsync(token));
        var waiting = cache.GetAsync([Root], gate, cancellationToken: token).AsTask();
        gate.Answer = null;
        Assert.Same(first, await Done(cache.GetAsync([Root], gate)));

        if (cancelled)
        {
            await source.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Done(waiting));
        }
        else
        {
            var failure = new InvalidOperationException("the gate");
            held.SetException(failure);
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => Done(waiting)));
        }

        gate.Asked.Clear();
        Assert.Same(first, await Done(cache.GetAsync([Root], gate)));
        Assert.Equal(cancelled ? 0 : 2, gate.Asked.Count);
        Assert.Equal(1, compiler.Calls);
    }

    [Fact]
    public async Task An_older_check_that_ends_later_does_not_shorten_an_admission()
    {
        var time = new ManualTime();
        var compiler = new FakeCompiler();
        var cache = Cache(compiler, time);
        var gate = Admits(Root, Part);
        var first = await Done(cache.GetAsync([Root], gate));
        time.Advance(TimeSpan.FromSeconds(30));
        var held = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        gate.Answer = _ => new(held.Task);
        var older = cache.GetAsync([Root], gate).AsTask();
        gate.Answer = null;
        time.Advance(TimeSpan.FromSeconds(20));
        Assert.Same(first, await Done(cache.GetAsync([Root], gate)));
        held.SetResult("1");
        Assert.Same(first, await Done(older));

        // 40 seconds after the older check began, and 20 after the newer one did.
        time.Advance(TimeSpan.FromSeconds(20));
        gate.Asked.Clear();
        Assert.Same(first, await Done(cache.GetAsync([Root], gate)));

        AssertAsked(gate);
        Assert.Equal(1, compiler.Calls);
    }

    [Fact]
    public async Task A_schema_that_is_removed_during_a_check_that_finds_a_change_is_compiled_and_kept()
    {
        var compiler = new FakeCompiler();
        var cache = Cache(compiler);
        var first = await Done(cache.GetAsync([Root], Admits(Root, Part)));
        var held = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = AdmitsSecond();
        gate.Answer = _ => new(held.Task);
        var checking = cache.GetAsync([Root], gate).AsTask();
        cache.Invalidate(Part);
        Assert.Equal(0, cache.Count);

        held.SetResult("2");

        var second = await Done(checking);
        Assert.NotSame(first, second);
        AssertAsked(gate, AsksRoot);
        Assert.Same(second, await Done(cache.GetAsync([Root], AdmitsSecond())));
        Assert.Equal(2, compiler.Calls);
        Assert.Equal(1, cache.Count);
        Assert.Equal(0, cache.WaitingRequests);
        Assert.Equal(0, cache.ActiveCompilations);
    }

    [Fact]
    public async Task A_replacement_is_kept_where_the_schema_was_evicted_meanwhile()
    {
        var held = Held();
        var compiler = new FakeCompiler { Before = (call, _) => call == 2 ? held.Task : Task.CompletedTask };
        var cache = Cache(compiler, max: 1);
        var gate = Admits(Root, Part, Third);
        await Done(cache.GetAsync([Root], gate));
        var owner = cache.GetAsync([Root], AdmitsSecond()).AsTask();
        var joined = cache.GetAsync([Root], AdmitsSecond()).AsTask();
        Assert.Equal(1, cache.WaitingRequests);
        var third = await Done(cache.GetAsync([Third], gate));
        Assert.Equal(1, cache.Count);
        Assert.Same(third, await Done(cache.GetAsync([Third], gate)));

        held.SetResult();

        var second = await Done(owner);
        Assert.Same(second, await Done(joined));
        Assert.Same(second, await Done(cache.GetAsync([Root], AdmitsSecond())));
        Assert.Equal(3, compiler.Calls);
        Assert.Equal(1, cache.Count);
        Assert.Equal(0, cache.WaitingRequests);
        Assert.Equal(0, cache.ActiveCompilations);
    }

    [Fact]
    public async Task A_relative_uri_invalidates_nothing()
    {
        var cache = Cache(new FakeCompiler());
        var relative = new Uri("root", UriKind.Relative);
        cache.Invalidate(relative);
        var first = await Done(cache.GetAsync([Root], Admits(Root, Part)));
        cache.Invalidate(relative);
        Assert.Equal(1, cache.Count);
        Assert.Same(first, await Done(cache.GetAsync([Root], Admits(Root, Part))));
        Assert.Throws<ArgumentNullException>(() => cache.Invalidate(null!));
    }

    [Fact]
    public async Task A_check_does_not_go_by_the_lists_of_the_schema()
    {
        var compiler = new FakeCompiler();
        var cache = Cache(compiler, interval: TimeSpan.Zero);
        var gate = Admits(Root, Part);
        var first = await Done(cache.GetAsync([Root], gate));
        Assert.IsType<List<SchemaDocumentVersion>>(first.Documents).Clear();

        Assert.Same(first, await Done(cache.GetAsync([Root], gate)));

        Assert.Equal(2, gate.Asked.Count);
        cache.Invalidate(Part);
        Assert.Equal(0, cache.Count);
    }

    /// <summary>
    /// The compiler here does not look at the catalog, so there is an entry. The catalog chooses
    /// what is not a URI for the root, which a second gate's request finds when it is checked.
    /// </summary>
    [Fact]
    public async Task A_root_that_cannot_be_looked_up_fails_its_request_before_the_gate_is_asked()
    {
        var root = new Uri("urn:r://[");
        var catalogUri = new Uri("mem://cache/catalog");
        var catalog = await XmlCatalog.LoadAsync([catalogUri], SchemaAccessGate.SuppliedOnly,
        [
            SchemaSource.FromText("<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\">"
                + "<rewriteURI uriStartString=\"urn:r:\" rewritePrefix=\"mem:\"/></catalog>", catalogUri),
        ]);
        Assert.Equal(SelectionKind.NotUri, catalog.Select(SchemaUri.Canonical(root)!.AbsoluteUri, null, default).Kind);
        var options = new SchemaCompileOptions { Catalog = catalog };
        var compiler = new FakeCompiler();
        var cache = Cache(compiler);
        var gate = Admits(root, Part);
        var first = await Done(cache.GetAsync([root], gate, options: options));
        var second = Admits(root, Part);

        await Assert.ThrowsAsync<SchemaCompilationException>(() => Done(cache.GetAsync([root], second, options: options)));

        Assert.Empty(second.Asked);
        Assert.Equal(1, compiler.Calls);
        Assert.Equal(1, cache.Count);
        Assert.Same(first, await Done(cache.GetAsync([root], gate, options: options)));
    }

    [Fact]
    public async Task The_checks_of_the_arguments_keep_their_order()
    {
        var cache = Cache(new FakeCompiler());
        var gate = Admits(Root, Part);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var relative = new Uri("relative.xsd", UriKind.Relative);

        // A root, then cancellation, then that there is a root, then the sources.
        Assert.Equal("roots", (await Assert.ThrowsAsync<ArgumentException>(
            () => Done(cache.GetAsync([relative], gate, [null!], cancellationToken: cancelled.Token)))).ParamName);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Done(cache.GetAsync([], gate, [null!], cancellationToken: cancelled.Token)));
        Assert.Equal("roots", (await Assert.ThrowsAsync<ArgumentException>(
            () => Done(cache.GetAsync([], gate, [null!])))).ParamName);
        await Assert.ThrowsAsync<ArgumentNullException>(() => Done(cache.GetAsync([Root], gate, [null!])));
    }

    [Fact]
    public async Task A_supplied_document_with_another_version_replaces_the_schema()
    {
        var compiler = new FakeCompiler();
        var cache = Cache(compiler);
        var gate = Admits(Part);
        var first = await Done(cache.GetAsync([Root], gate, [Source(Root)]));

        var second = await Done(cache.GetAsync([Root], gate, [Source(Root, "two")]));

        Assert.NotSame(first, second);
        Assert.Same(second, await Done(cache.GetAsync([Root], gate, [Source(Root, "two")])));
        Assert.Equal(1, cache.Count);
        Assert.Equal(2, compiler.Calls);
    }

    [Fact]
    public async Task A_schema_whose_origins_are_unknown_is_not_reused()
    {
        var compiler = new FakeCompiler { RecordsOrigins = false };
        var cache = Cache(compiler);
        var gate = Admits(Root, Part);
        await Done(cache.GetAsync([Root], gate));
        await Done(cache.GetAsync([Root], gate));
        Assert.Equal(2, compiler.Calls);
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public async Task Null_and_duplicate_sources_are_refused_before_reuse()
    {
        var compiler = new FakeCompiler();
        var cache = Cache(compiler);
        var gate = Admits(Root, Part);
        await Done(cache.GetAsync([Root], gate));

        await Assert.ThrowsAsync<ArgumentNullException>(() => Done(cache.GetAsync([Root], gate, [null!])));
        await Assert.ThrowsAsync<ArgumentException>(() => Done(cache.GetAsync([Root], gate, [Source(Other), Source(Other)])));
        Assert.Equal(1, compiler.Calls);
    }

    [Fact]
    public async Task The_interval_starts_before_a_compilation_and_before_a_check()
    {
        var time = new ManualTime();
        var compiler = new FakeCompiler
        {
            Before = (_, _) =>
            {
                time.Advance(TimeSpan.FromSeconds(30));
                return Task.CompletedTask;
            },
        };
        var cache = Cache(compiler, time);
        var gate = Admits(Root, Part);
        var first = await Done(cache.GetAsync([Root], gate));

        // The compilation took the whole interval.
        gate.Answer = request =>
        {
            time.Advance(TimeSpan.FromSeconds(15));
            return new(gate.Versions[request.Uri.AbsoluteUri]);
        };
        Assert.Same(first, await Done(cache.GetAsync([Root], gate)));
        Assert.Equal(2, gate.Asked.Count);

        // And so did that check.
        gate.Answer = null;
        Assert.Same(first, await Done(cache.GetAsync([Root], gate)));
        Assert.Equal(4, gate.Asked.Count);

        // This check took no time.
        Assert.Same(first, await Done(cache.GetAsync([Root], gate)));
        Assert.Equal(4, gate.Asked.Count);
        Assert.Equal(1, compiler.Calls);
    }

    [Fact]
    public async Task A_gate_object_that_is_new_is_asked_even_with_an_infinite_interval()
    {
        var compiler = new FakeCompiler();
        var cache = Cache(compiler, interval: Timeout.InfiniteTimeSpan);
        var first = await Done(cache.GetAsync([Root], Admits(Root, Part)));
        var second = Admits(Root, Part);

        Assert.Same(first, await Done(cache.GetAsync([Root], second)));
        Assert.Same(first, await Done(cache.GetAsync([Root], second)));
        Assert.Equal(2, second.Asked.Count);
        // One of its two documents is not enough.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Done(cache.GetAsync([Root], Admits(Root))));
    }

    [Fact]
    public async Task An_older_check_does_not_undo_a_refusal()
    {
        var compiler = new FakeCompiler();
        var cache = Cache(compiler, interval: TimeSpan.Zero);
        var gate = Admits(Root, Part);
        var first = await Done(cache.GetAsync([Root], gate));
        var held = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        gate.Answer = _ => new(held.Task);
        var older = cache.GetAsync([Root], gate).AsTask();

        gate.Answer = _ => new((string?)null);
        Assert.NotSame(first, await Done(cache.GetAsync([Root], gate)));
        gate.Answer = null;
        held.SetResult("1");

        Assert.NotSame(first, await Done(older));
        Assert.Equal(3, compiler.Calls);
        // A check that starts after the refusal may admit the schema again.
        Assert.Same(first, await Done(cache.GetAsync([Root], gate)));
    }

    [Fact]
    public async Task A_gate_exception_reaches_only_its_own_request()
    {
        var compiler = new FakeCompiler();
        var cache = Cache(compiler, interval: TimeSpan.Zero);
        var gate = Admits(Root, Part);
        var first = await Done(cache.GetAsync([Root], gate));
        // A cancellation that this request did not ask for is the gate's own failure.
        var failure = new OperationCanceledException("gate");
        gate.Answer = _ => throw failure;

        Assert.Same(failure, await Assert.ThrowsAsync<OperationCanceledException>(() => Done(cache.GetAsync([Root], gate))));

        gate.Answer = null;
        Assert.Same(first, await Done(cache.GetAsync([Root], gate)));
        Assert.Equal(1, compiler.Calls);
    }

    [Fact]
    public async Task A_root_is_asked_for_in_the_words_of_the_request()
    {
        var compiler = new FakeCompiler();
        var cache = Cache(compiler);
        var first = await Done(cache.GetAsync([Root], Admits(Root, Part)));
        var gate = Admits(Root, Part);
        var sameRoot = new Uri("MEM://cache/root");

        Assert.Same(first, await Done(cache.GetAsync([sameRoot], gate)));

        Assert.Equal(new SchemaDocumentRequest(sameRoot, "MEM://cache/root", null), gate.Asked[0]);
        Assert.Equal("MEM://cache/root", gate.Asked[0].Location);
        Assert.Equal("part", gate.Asked[1].Location);
        Assert.Equal(Root, gate.Asked[1].Referrer);
    }

    [Fact]
    public async Task A_second_change_is_compiled_for_the_request_alone()
    {
        var compiler = new FakeCompiler();
        var cache = Cache(compiler, interval: TimeSpan.Zero);
        var other = Admits(Root, Part);
        await Done(cache.GetAsync([Root], other));
        var gate = Admits(Root, Part);
        var changes = 0;
        gate.Answer = async _ =>
        {
            // Ends by itself, whatever the cache does.
            if (++changes > 5)
                return "1";
            cache.Clear();
            await cache.GetAsync([Root], other);
            return "changed";
        };

        await Done(cache.GetAsync([Root], gate));

        // Two checks, each of which ends at the first document.
        Assert.Equal(2, changes);
        Assert.Equal(4, compiler.Calls);
        // The entry that replaced the one being checked is not removed.
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public async Task A_shared_result_is_checked_for_each_request()
    {
        var held = Held();
        var compiler = new FakeCompiler { Before = (call, _) => call == 1 ? held.Task : Task.CompletedTask };
        var cache = Cache(compiler);
        var owner = cache.GetAsync([Root], Admits(Root, Part)).AsTask();
        var admitted = cache.GetAsync([Root], Admits(Root, Part)).AsTask();
        var refused = cache.GetAsync([Root], Admits(Root)).AsTask();
        Assert.Equal(2, cache.WaitingRequests);

        held.SetResult();

        Assert.Same(await Done(owner), await Done(admitted));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Done(refused));
        Assert.Equal(2, compiler.Calls);
        Assert.Equal(0, cache.WaitingRequests);
        Assert.Equal(0, cache.ActiveCompilations);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_failure_or_cancellation_is_not_shared(bool cancelled)
    {
        var held = Held();
        using var source = new CancellationTokenSource();
        var compiler = new FakeCompiler { Before = (call, token) => call == 1 ? held.Task.WaitAsync(token) : Task.CompletedTask };
        var cache = Cache(compiler);
        var owner = cache.GetAsync([Root], Admits(Root, Part), cancellationToken: source.Token).AsTask();
        var succeeds = cache.GetAsync([Root], Admits(Root, Part)).AsTask();
        var fails = cache.GetAsync([Root], new FakeGate()).AsTask();
        Assert.Equal(2, cache.WaitingRequests);
        var failure = new InvalidOperationException("owner only");

        if (cancelled)
        {
            await source.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Done(owner));
        }
        else
        {
            held.SetException(failure);
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => Done(owner)));
        }

        Assert.NotNull(await Done(succeeds));
        var own = await Assert.ThrowsAsync<InvalidOperationException>(() => Done(fails));
        Assert.Equal("not admitted", own.Message);
        Assert.Equal(3, compiler.Calls);
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.WaitingRequests);
        Assert.Equal(0, cache.ActiveCompilations);
    }

    [Fact]
    public async Task A_joined_request_leaves_at_its_deadline_or_when_cancelled()
    {
        var time = new ManualTime();
        var held = Held();
        var compiler = new FakeCompiler { Before = (_, _) => held.Task };
        var cache = Cache(compiler, time);
        using var source = new CancellationTokenSource();
        var owner = cache.GetAsync([Root], Admits(Root, Part)).AsTask();
        var cancelled = cache.GetAsync([Root], Admits(Root, Part), cancellationToken: source.Token).AsTask();
        var late = cache.GetAsync([Root], Admits(Root, Part)).AsTask();

        await source.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Done(cancelled));
        Assert.Equal(1, cache.WaitingRequests);
        time.Advance(TimeSpan.FromSeconds(30));
        await Assert.ThrowsAsync<SchemaCacheBusyException>(() => Done(late));

        Assert.Equal(0, cache.WaitingRequests);
        Assert.Equal(1, cache.ActiveCompilations);
        held.SetResult();
        await Done(owner);
        Assert.Equal(1, compiler.Calls);
    }

    [Fact]
    public async Task Compilations_and_waiting_requests_are_limited()
    {
        var held = Held();
        var compiler = new FakeCompiler { Before = (call, _) => call == 1 ? held.Task : Task.CompletedTask };
        var cache = Cache(compiler, active: 1, waiting: 1);
        var gate = Admits(Root, Part, Other, Third);
        var owner = cache.GetAsync([Root], gate).AsTask();
        var queued = cache.GetAsync([Other], gate).AsTask();

        // Full for a new schema, and for one that is being compiled or is queued.
        await Assert.ThrowsAsync<SchemaCacheBusyException>(() => Done(cache.GetAsync([Third], gate)));
        await Assert.ThrowsAsync<SchemaCacheBusyException>(() => Done(cache.GetAsync([Root], gate)));
        await Assert.ThrowsAsync<SchemaCacheBusyException>(() => Done(cache.GetAsync([Other], gate)));
        Assert.Equal(1, compiler.Calls);
        Assert.Equal(1, cache.QueuedRequests);

        // Another cache has limits of its own.
        await Done(Cache(new FakeCompiler(), active: 1, waiting: 0).GetAsync([Root], gate));

        held.SetResult();
        await Done(owner);
        await Done(queued);
        // Nothing is left behind by the refused requests.
        await Done(cache.GetAsync([Third], gate));
        Assert.Equal(3, compiler.Calls);
        Assert.Equal(0, cache.WaitingRequests);
        Assert.Equal(0, cache.ActiveCompilations);
    }

    [Fact]
    public async Task A_compilation_for_one_request_alone_is_limited_too()
    {
        var held = Held();
        var compiler = new FakeCompiler { Before = (call, _) => call == 2 ? held.Task : Task.CompletedTask };
        var cache = Cache(compiler, active: 1, waiting: 0);
        var gate = Admits(Root, Part, Other);
        await Done(cache.GetAsync([Root], gate));
        var owner = cache.GetAsync([Other], gate).AsTask();

        // Another origin, and a gate that refuses.
        await Assert.ThrowsAsync<SchemaCacheBusyException>(() => Done(cache.GetAsync([Root], gate, [Source(Part)])));
        await Assert.ThrowsAsync<SchemaCacheBusyException>(() => Done(cache.GetAsync([Root], new FakeGate())));
        // What is cached needs no permit.
        await Done(cache.GetAsync([Root], gate));
        Assert.Equal(2, compiler.Calls);

        held.SetResult();
        await Done(owner);
        Assert.Equal(0, cache.ActiveCompilations);
    }

    [Fact]
    public async Task The_queue_is_first_in_first_out_and_a_cancelled_request_leaves_it()
    {
        var held = Held();
        var compiler = new FakeCompiler { Before = (call, _) => call == 1 ? held.Task : Task.CompletedTask };
        var cache = Cache(compiler, active: 1, waiting: 3);
        var gate = Admits(Root, Part, Other, Third);
        using var source = new CancellationTokenSource();
        var owner = cache.GetAsync([Root], gate).AsTask();
        var cancelled = cache.GetAsync([Part], gate, cancellationToken: source.Token).AsTask();
        var second = cache.GetAsync([Other], gate).AsTask();
        var third = cache.GetAsync([Third], gate).AsTask();

        await source.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Done(cancelled));
        Assert.Equal(2, cache.QueuedRequests);
        held.SetResult();
        await Done(owner);
        await Done(second);
        await Done(third);

        Assert.Equal([Root, Other, Third], compiler.Started);
        Assert.Equal(0, cache.WaitingRequests);
        Assert.Equal(0, cache.ActiveCompilations);
    }

    [Fact]
    public async Task A_queued_compilation_that_times_out_shares_nothing_and_keeps_no_place()
    {
        var time = new ManualTime();
        var held = Held();
        var compiler = new FakeCompiler { Before = (call, _) => call == 1 ? held.Task : Task.CompletedTask };
        var cache = Cache(compiler, time, active: 1);
        var gate = Admits(Root, Part, Other);
        var owner = cache.GetAsync([Root], gate).AsTask();
        var queued = cache.GetAsync([Other], gate).AsTask();
        time.Advance(TimeSpan.FromSeconds(20));
        var joined = cache.GetAsync([Other], gate).AsTask();

        time.Advance(TimeSpan.FromSeconds(10));
        await Assert.ThrowsAsync<SchemaCacheBusyException>(() => Done(queued));
        // The request that waited for it is now in the queue itself.
        await Until(() => cache.QueuedRequests == 1 && time.TimersCreated == 3);
        Assert.Equal(1, cache.WaitingRequests);

        held.SetResult();
        await Done(owner);
        await Done(joined);
        Assert.Equal(2, compiler.Calls);
        Assert.Equal(0, cache.WaitingRequests);
        Assert.Equal(0, cache.ActiveCompilations);
    }

    [Fact]
    public async Task A_request_keeps_its_place_and_deadline_when_it_moves_to_the_queue()
    {
        var time = new ManualTime();
        var first = Held();
        var second = Held();
        var compiler = new FakeCompiler
        {
            Before = (call, _) => call switch { 1 => first.Task, 2 => second.Task, _ => Task.CompletedTask },
        };
        var cache = Cache(compiler, time, active: 1, waiting: 2);
        var gate = Admits(Root, Part, Other);
        var owner = cache.GetAsync([Root], gate).AsTask();
        var moved = cache.GetAsync([Root], gate).AsTask();
        var queued = cache.GetAsync([Other], gate).AsTask();
        Assert.Equal(2, cache.WaitingRequests);
        Assert.Equal(1, cache.QueuedRequests);

        time.Advance(TimeSpan.FromSeconds(20));
        first.SetException(new InvalidOperationException("owner only"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Done(owner));
        // One timer for each of the two first waits, and one for the move.
        await Until(() => compiler.Calls == 2 && cache.QueuedRequests == 1 && time.TimersCreated == 3);
        Assert.Equal(1, cache.WaitingRequests);
        Assert.Equal(1, cache.ActiveCompilations);

        time.Advance(TimeSpan.FromSeconds(10));
        await Assert.ThrowsAsync<SchemaCacheBusyException>(() => Done(moved));

        second.SetResult();
        await Done(queued);
        Assert.Equal(2, compiler.Calls);
        Assert.Equal(0, cache.WaitingRequests);
        Assert.Equal(0, cache.ActiveCompilations);
    }

    [Fact]
    public async Task Clear_detaches_a_compilation_but_not_its_permit()
    {
        var first = Held();
        var second = Held();
        var compiler = new FakeCompiler { Before = (call, _) => call == 1 ? first.Task : second.Task };
        var cache = Cache(compiler, active: 1);
        var gate = Admits(Root, Part);
        var detached = cache.GetAsync([Root], gate).AsTask();
        var joined = cache.GetAsync([Root], gate).AsTask();

        cache.Clear();
        var current = cache.GetAsync([Root], gate).AsTask();
        Assert.Equal(1, compiler.Calls);
        Assert.Equal(1, cache.ActiveCompilations);

        first.SetResult();
        var old = await Done(detached);
        Assert.Same(old, await Done(joined));
        Assert.Equal(0, cache.Count);
        second.SetResult();
        var kept = await Done(current);

        Assert.NotSame(old, kept);
        Assert.Same(kept, await Done(cache.GetAsync([Root], gate)));
        Assert.Equal(2, compiler.Calls);
        Assert.Equal(0, cache.ActiveCompilations);
    }

    [Fact]
    public async Task Compilations_in_progress_are_not_entries_and_evict_nothing()
    {
        var held = Held();
        var compiler = new FakeCompiler { Before = (call, _) => call is 1 or 4 ? Task.CompletedTask : held.Task };
        var cache = Cache(compiler, max: 1);
        var gate = Admits(Root, Part, Other, Third);
        var first = await Done(cache.GetAsync([Root], gate));
        var other = cache.GetAsync([Other], gate).AsTask();
        var third = cache.GetAsync([Third], gate).AsTask();

        Assert.Equal(1, cache.Count);
        Assert.Same(first, await Done(cache.GetAsync([Root], gate)));
        // One that ends while the others run is the newest entry, and the only one kept.
        var part = await Done(cache.GetAsync([Part], gate));
        Assert.Equal(1, cache.Count);
        Assert.Same(part, await Done(cache.GetAsync([Part], gate)));
        Assert.Equal(4, compiler.Calls);

        held.SetResult();
        await Done(other);
        await Done(third);
        Assert.Equal(1, cache.Count);
    }

    [Theory]
    [InlineData(0, 256, 30)]
    [InlineData(1025, 256, 30)]
    [InlineData(4, -1, 30)]
    [InlineData(4, 1_000_001, 30)]
    [InlineData(4, 256, 0)]
    [InlineData(4, 256, -1)]
    [InlineData(4, 256, 86_401)]
    public void Limits_outside_their_range_are_refused(int active, int waiting, int seconds)
        => Assert.Throws<ArgumentOutOfRangeException>(() => new SchemaCache(new SchemaCacheOptions
        {
            MaxConcurrentCompilations = active,
            MaxWaitingRequests = waiting,
            MaxWaitTime = TimeSpan.FromSeconds(seconds),
        }));

    [Fact]
    public void The_defaults_are_finite_and_an_infinite_wait_is_refused()
    {
        var options = new SchemaCacheOptions();
        Assert.Equal(4, options.MaxConcurrentCompilations);
        Assert.Equal(256, options.MaxWaitingRequests);
        Assert.Equal(TimeSpan.FromSeconds(30), options.MaxWaitTime);
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new SchemaCache(new SchemaCacheOptions { MaxWaitTime = Timeout.InfiniteTimeSpan }));
    }

    /// <summary>Not a kind of exception that a caller takes for a fault in the schema.</summary>
    [Fact]
    public void The_busy_exception_is_a_kind_of_its_own()
    {
        Assert.Equal(typeof(Exception), typeof(SchemaCacheBusyException).BaseType);
        Assert.True(typeof(SchemaCacheBusyException).IsSealed);
        Assert.Empty(typeof(SchemaCacheBusyException).GetConstructors());
        Assert.Null(new SchemaCacheBusyException().InnerException);
        Assert.Equal("The schema cache is too busy, or the request waited too long.", new SchemaCacheBusyException().Message);
    }

    /// <summary>The public constructor uses the real compiler. With nothing supplied it has nothing to read.</summary>
    [Fact]
    public async Task The_public_constructor_uses_the_compiler()
        => await Assert.ThrowsAsync<SchemaCompilationException>(
            () => Done(new SchemaCache().GetAsync([Root], SchemaAccessGate.SuppliedOnly)));
}
