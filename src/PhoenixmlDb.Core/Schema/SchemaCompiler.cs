using System.Runtime.ExceptionServices;
using System.Xml;
using System.Xml.Schema;

namespace PhoenixmlDb.Core.Schema;

/// <summary>
/// Compiles a schema from root documents, reading every document of it through one
/// <see cref="ISchemaAccessGate"/> or from the <see cref="SchemaSource"/> documents the host supplies.
/// </summary>
/// <remarks>
/// A compilation has two steps. First the whole closure is read: the roots, then every document
/// they include, import or redefine, and so on, each one once, each through the gate or from a
/// source, within the limits of <see cref="SchemaCompileOptions"/>. Then the schema is compiled
/// from what was read, in memory. Nothing is fetched during the second step: a document the
/// schema compiler asks for that the first step did not read fails the compilation. So does a
/// document that is not well-formed, whether it is a root or not.
/// <para>
/// An address may have at most 65,519 characters. The links of one schema may make addresses of
/// about 16.8 million characters in all, and 4 more for each byte of a document that is read
/// within its limits; each address also counts as 64 more. Past a limit, or where an address
/// cannot be made again from its own text, the compilation fails. Where a catalog chooses such an
/// address, or one that is not a URI, nothing else is tried. These limits are not a limit on
/// memory or on time.
/// </para>
/// <para>
/// Documents whose addresses are equal as a <see cref="Uri"/>, and differ for example only in a
/// fragment, must have the same content, and their references must lead to the same documents in
/// this sense. Otherwise the compilation fails. The schema compiler is then given one of these
/// addresses, so a diagnostic can name another one than a reference does. Every document is still
/// one of <see cref="CompiledSchema.Documents"/>.
/// </para>
/// </remarks>
public static class SchemaCompiler
{
    private const string XsdNamespace = "http://www.w3.org/2001/XMLSchema";

    /// <summary>
    /// How deeply a schema document's elements may nest. Real schemas stay well under a hundred
    /// levels, and the schema loader slows sharply with depth and cannot be cancelled, so a small
    /// document nested tens of thousands of levels deep could occupy a host for minutes.
    /// </summary>
    public const int MaxNestingDepth = 512;

    /// <summary>Compiles the schema rooted at <paramref name="roots"/>.</summary>
    /// <param name="roots">The absolute URIs of the root documents.</param>
    /// <param name="gate">Reads every document that <paramref name="sources"/> does not supply.</param>
    /// <param name="sources">Documents the host supplies, each named by its URI.</param>
    /// <param name="options">Limits on what is read; <see cref="SchemaCompileOptions.Default"/> when null.</param>
    /// <param name="cancellationToken">
    /// Given to the gate and the sources, and looked at between documents. The compile step
    /// itself, once everything is read, cannot be interrupted.
    /// </param>
    /// <exception cref="SchemaCompilationException">
    /// A document is not available, is too large, is not well-formed, has a document type
    /// declaration or nests too deeply, an address is refused or past a limit, or the schema does
    /// not compile.
    /// <see cref="SchemaCompilationException.Diagnostics"/> has what was reported.
    /// </exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public static async ValueTask<CompiledSchema> CompileAsync(IEnumerable<Uri> roots, ISchemaAccessGate gate,
        IEnumerable<SchemaSource>? sources = null, SchemaCompileOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(roots);
        ArgumentNullException.ThrowIfNull(gate);
        var rootList = roots.ToArray();
        if (rootList.Length == 0)
            throw new ArgumentException("At least one root schema is needed.", nameof(roots));
        foreach (var root in rootList)
            if (root is null || !root.IsAbsoluteUri)
                throw new ArgumentException($"A root schema needs an absolute URI; '{root}' is not one.", nameof(roots));

        var compileOptions = options ?? SchemaCompileOptions.Default;
        var closure = new Closure(gate, sources, compileOptions);
        var requested = CanonicalRoots(rootList);
        closure.CheckSources();
        await closure.ReadAsync(rootList, requested, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var diagnostics = new List<SchemaDiagnostic>(closure.Errors);
        if (diagnostics.Count == 0)
            Build(closure, diagnostics, compileOptions.PatternMatchTimeout);

        var errors = diagnostics.Where(d => d.Severity == SchemaSeverity.Error).ToArray();
        if (errors.Length > 0)
            throw new SchemaCompilationException(
                "The schema could not be compiled: " + errors[0].Message
                + (errors.Length > 1 ? $" (and {errors.Length - 1} more)" : ""),
                diagnostics);
        return new CompiledSchema(closure.Set!, requested, closure.Documents, diagnostics, gate.Identity, closure.Requests,
            compileOptions.PatternMatchTimeout)
        {
            SourceDocuments = closure.SourceDocuments,
        };
    }

    /// <summary>What became of an address that a root, a link or a catalog names.</summary>
    internal enum Link
    {
        Valid,

        /// <summary>The location as it is written is not a URI.</summary>
        NotUri,

        /// <summary>The address has no canonical form.</summary>
        Refused,

        /// <summary>The catalog chose an entry that gives no URI.</summary>
        CatalogNotUri,

        /// <summary>The address is too long, or past what is allowed.</summary>
        OverLimit,
    }

    /// <summary>
    /// A document to read. <paramref name="Uri"/> is its canonical URI, by which everything but
    /// the gate knows it. <paramref name="Own"/> is what this caller's gate is asked.
    /// </summary>
    internal readonly record struct DocumentRequest(Uri Uri, SchemaDocumentRequest Own);

    /// <summary>The canonical form of each root, in the same order, with any that are given twice.</summary>
    internal static Uri[] CanonicalRoots(Uri[] roots)
    {
        var canonical = new Uri[roots.Length];
        for (var i = 0; i < roots.Length; i++)
            canonical[i] = RequireHostUri(roots[i]);
        return canonical;
    }

    /// <summary>The canonical form of a URI the host gives. A failure does not name it.</summary>
    internal static Uri RequireHostUri(Uri uri)
        => SchemaUri.CanonicalHostUri(uri, out var tooLong) ?? throw LinkFailure(tooLong ? Link.OverLimit : Link.Refused);

    /// <summary>
    /// Where each root is read from, in order, and what is asked for each document, once. A root
    /// that the catalog does not map is asked for in the caller's own words. A document that is
    /// both a root and referred to is read as a root.
    /// </summary>
    /// <param name="roots">The roots as the caller gives them.</param>
    /// <param name="requested">Their <see cref="CanonicalRoots"/>.</param>
    /// <param name="options">The options, with the catalog.</param>
    /// <param name="cancellationToken">Looked at before, between and after the lookups.</param>
    internal static (Uri[] Mapped, List<DocumentRequest> Distinct) RootRequests(Uri[] roots, Uri[] requested,
        SchemaCompileOptions options, CancellationToken cancellationToken)
    {
        var mapped = new Uri[roots.Length];
        var distinct = new List<DocumentRequest>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < roots.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var selected = options.Catalog?.Select(requested[i].AbsoluteUri, null, cancellationToken) ?? default;
            var ask = roots[i];
            mapped[i] = requested[i];
            if (selected.Kind != SelectionKind.None)
            {
                var link = CheckSelected(selected, out var target);
                if (link != Link.Valid)
                    throw LinkFailure(link);
                ask = mapped[i] = target!;
            }
            if (seen.Add(mapped[i].AbsoluteUri))
                distinct.Add(new DocumentRequest(mapped[i], new SchemaDocumentRequest(ask, roots[i].OriginalString, null)));
        }
        cancellationToken.ThrowIfCancellationRequested();
        return (mapped, distinct);
    }

    /// <summary>Whether what the catalog chose can be used. Nothing else is tried where it cannot.</summary>
    private static Link CheckSelected(Selection selected, out Uri? target)
    {
        target = null;
        switch (selected.Kind)
        {
            case SelectionKind.NotUri:
                return Link.CatalogNotUri;
            case SelectionKind.OverLimit:
                return Link.OverLimit;
            default:
                target = SchemaUri.Canonical(selected.Target!);
                return target is null ? Link.Refused : Link.Valid;
        }
    }

    /// <summary>What is said of an address that cannot be used. It names no address.</summary>
    private static string MessageOf(Link link) => link switch
    {
        Link.OverLimit => AddressAllowance.LimitMessage,
        Link.CatalogNotUri => "The XML catalog gives an address that is not a URI.",
        _ => SchemaUri.RefusedMessage,
    };

    private static SchemaCompilationException LinkFailure(Link link)
        => new(MessageOf(link), [new SchemaDiagnostic(SchemaSeverity.Error, MessageOf(link))]);

    /// <summary>
    /// The first step alone: reads the closure of <paramref name="roots"/> exactly as
    /// <see cref="CompileAsync"/> does, and returns the documents for a caller that adds them to a
    /// schema set of its own (the XQuery schema provider, whose set grows with each import).
    /// </summary>
    /// <exception cref="SchemaCompilationException">A document could not be read, or is not allowed.</exception>
    internal static async ValueTask<LoadedSchemaDocuments> ReadAsync(IEnumerable<Uri> roots, ISchemaAccessGate gate,
        IEnumerable<SchemaSource>? sources, SchemaCompileOptions? options, CancellationToken cancellationToken)
    {
        var rootList = roots.ToArray();
        var closure = new Closure(gate, sources, options ?? SchemaCompileOptions.Default);
        var requested = CanonicalRoots(rootList);
        closure.CheckSources();
        await closure.ReadAsync(rootList, requested, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (closure.Errors.Count > 0)
            throw new SchemaCompilationException(
                closure.Errors[0].Message + (closure.Errors.Count > 1 ? $" (and {closure.Errors.Count - 1} more)" : ""),
                closure.Errors);
        return new LoadedSchemaDocuments(closure);
    }

    /// <inheritdoc cref="ReadAsync"/>
    internal static LoadedSchemaDocuments Read(IEnumerable<Uri> roots, ISchemaAccessGate gate,
        IEnumerable<SchemaSource>? sources = null, SchemaCompileOptions? options = null)
    {
        var pending = ReadAsync(roots, gate, sources, options, CancellationToken.None);
        return pending.IsCompletedSuccessfully ? pending.Result : pending.AsTask().GetAwaiter().GetResult();
    }

    /// <summary>The documents of one schema, read and checked, not yet in any schema set.</summary>
    internal sealed class LoadedSchemaDocuments
    {
        private readonly Closure _closure;

        internal LoadedSchemaDocuments(Closure closure) => _closure = closure;

        /// <summary>Every document that was read, with the version read.</summary>
        public IReadOnlyList<SchemaDocumentVersion> Documents => _closure.Documents;

        /// <summary>
        /// Adds the roots to <paramref name="set"/>, which takes what they refer to from the
        /// documents read here and from nowhere else. The set is not compiled. Returns what the
        /// set asked for and was not given: the first of it. A schema document that does not parse
        /// throws as <see cref="XmlSchemaSet.Add(string, XmlReader)"/> does. An unexpected
        /// exception while the set takes a document is kept and thrown after that step. When this
        /// throws, or what it returns is not empty, the set may have some of the documents and
        /// must not be used. What the set had before is not compared with these documents.
        /// </summary>
        /// <param name="set">The set to add to.</param>
        /// <param name="targetNamespace">
        /// The namespace the roots must declare, or null to take each document's own.
        /// </param>
        public IReadOnlyList<SchemaDiagnostic> AddTo(XmlSchemaSet set, string? targetNamespace)
        {
            var resolver = new LoadedOnlyResolver(_closure, set);
            set.XmlResolver = resolver;
            try
            {
                AddRoots(set, _closure, resolver, targetNamespace);
            }
            finally
            {
                // Nothing is to be fetched after this, and the resolver holds every document's bytes.
                set.XmlResolver = null;
            }
            return resolver.NotLoaded;
        }
    }

    private static void AddRoots(XmlSchemaSet set, Closure closure, LoadedOnlyResolver resolver, string? targetNamespace)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        void Add(Uri uri, string? declared) => resolver.Run(() =>
        {
            using var content = closure.Content(uri)!;
            using var xml = XmlReader.Create(content, settings, uri.AbsoluteUri);
            set.Add(declared, xml);
        });

        // The roots, where the catalog maps them to; then what the catalog gave for an import
        // that names only a namespace, which the schema compiler has no location to ask for.
        var added = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in closure.MappedRoots)
            if (added.Add(root.AbsoluteUri))
                Add(root, targetNamespace);
        foreach (var imported in closure.ImportedByNamespace)
            if (added.Add(imported.AbsoluteUri))
                Add(imported, null);
    }

    /// <summary>
    /// <see cref="CompileAsync"/> for a caller that cannot wait asynchronously. It blocks the
    /// calling thread until the gate and the sources have answered, so it is for hosts whose gate
    /// and sources answer at once (files, text, resources) or that may block a thread.
    /// </summary>
    public static CompiledSchema Compile(IEnumerable<Uri> roots, ISchemaAccessGate gate,
        IEnumerable<SchemaSource>? sources = null, SchemaCompileOptions? options = null)
    {
        var pending = CompileAsync(roots, gate, sources, options, CancellationToken.None);
        return pending.IsCompletedSuccessfully ? pending.Result : pending.AsTask().GetAwaiter().GetResult();
    }

    /// <summary>The second step: compile from the documents that were read, fetching nothing.</summary>
    private static void Build(Closure closure, List<SchemaDiagnostic> diagnostics, TimeSpan? patternMatchTimeout)
    {
        var set = new XmlSchemaSet();
        var resolver = new LoadedOnlyResolver(closure, set);
        set.XmlResolver = resolver;
        // A warning that carries another exception is about a document or a location that could not
        // be used, which is an error here.
        set.ValidationEventHandler += (_, e) => diagnostics.Add(SchemaDiagnostic.From(e.Exception,
            e.Exception.InnerException is null ? e.Severity : XmlSeverityType.Error));
        try
        {
            AddRoots(set, closure, resolver, targetNamespace: null);
            // Some of these steps process the documents again, so the resolver stays until the end.
            resolver.Run(() => SchemaPatternGuard.MatchWholeCharacters(set));
            if (patternMatchTimeout is { } limit)
            {
                // Compiling matches the schema's own values against its patterns, with no limit.
                resolver.Run(() => SchemaPatternGuard.CheckSchemaLiterals(set, limit,
                    new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal)));
                resolver.Run(set.Compile);
                resolver.Run(() => SchemaPatternGuard.CompileWithCharacterLengths(set));
                resolver.Run(() => SchemaPatternGuard.Bound(set, limit));
            }
            else
            {
                resolver.Run(set.Compile);
                resolver.Run(() => SchemaPatternGuard.CompileWithCharacterLengths(set));
            }
        }
        catch (SchemaCompilationException ex)
        {
            diagnostics.AddRange(ex.Diagnostics);
        }
        catch (NotSupportedException ex)
        {
            diagnostics.Add(new SchemaDiagnostic(SchemaSeverity.Error, ex.Message));
        }
        catch (XmlSchemaException ex)
        {
            diagnostics.Add(SchemaDiagnostic.From(ex, XmlSeverityType.Error));
        }
        catch (XmlException ex)
        {
            diagnostics.Add(new SchemaDiagnostic(SchemaSeverity.Error, ex.Message,
                string.IsNullOrEmpty(ex.SourceUri) ? null : ex.SourceUri, ex.LineNumber, ex.LinePosition));
        }
        finally
        {
            // Nothing reads through the resolver after compilation; leaving it would keep every
            // document's bytes alive for as long as the compiled schema is cached.
            set.XmlResolver = null;
        }
        // What the compiler asked for and was not given goes first: the rest is mostly its consequence.
        diagnostics.InsertRange(0, resolver.NotLoaded);
        closure.Set = set;
    }

    /// <summary>The first step: the documents of one compilation, each read once.</summary>
    internal sealed class Closure
    {
        private readonly ISchemaAccessGate _gate;
        private readonly SchemaCompileOptions _options;
        private readonly Dictionary<string, SchemaSource> _sources = new(StringComparer.Ordinal);
        private readonly Dictionary<string, byte[]> _content = new(StringComparer.Ordinal);
        private readonly List<SchemaDocumentVersion> _documents = [];
        private readonly Dictionary<string, SchemaDocumentRequest> _requests = new(StringComparer.Ordinal);
        private readonly ReadBudget _reads;
        private readonly HashSet<string> _sourceDocuments = new(StringComparer.Ordinal);

        // Every document that is to be read, whether or not it has been.
        private readonly HashSet<string> _asked = new(StringComparer.Ordinal);
        private readonly HashSet<string> _imported = new(StringComparer.Ordinal);

        // What each location in each document stands for, or, once the closure is read, the one
        // document of its group. The schema compiler is given the same.
        private readonly Dictionary<(string Base, string Location), Uri> _links = new();
        private readonly AddressAllowance _allowance;

        public Closure(ISchemaAccessGate gate, IEnumerable<SchemaSource>? sources, SchemaCompileOptions options)
            : this(gate, sources, options, new AddressAllowance())
        {
        }

        /// <summary>A closure, with the allowance its links take their addresses from.</summary>
        internal Closure(ISchemaAccessGate gate, IEnumerable<SchemaSource>? sources, SchemaCompileOptions options,
            AddressAllowance allowance)
        {
            _allowance = allowance;
            _gate = gate;
            _options = options;
            _reads = new ReadBudget(options.MaxDocumentBytes, options.MaxTotalBytes);
            foreach (var source in sources ?? [])
            {
                ArgumentNullException.ThrowIfNull(source);
                if (!_sources.TryAdd(source.Uri.AbsoluteUri, source))
                    throw new ArgumentException($"Two schema sources are named '{source.Uri.AbsoluteUri}'.", nameof(sources));
            }
        }

        public List<SchemaDiagnostic> Errors { get; } = [];

        public IReadOnlyList<SchemaDocumentVersion> Documents => _documents;

        public IReadOnlyDictionary<string, SchemaDocumentRequest> Requests => _requests;

        /// <summary>The documents that a source supplied. The gate opened the others.</summary>
        public IReadOnlySet<string> SourceDocuments => _sourceDocuments;

        public XmlSchemaSet? Set { get; set; }

        public MemoryStream? Content(Uri uri)
            => _content.TryGetValue(uri.AbsoluteUri, out var bytes) ? new MemoryStream(bytes, writable: false) : null;

        /// <summary>
        /// Documents the catalog gave for an import that names a namespace and no location. Once
        /// the closure is read, each is the one document of its group, and can be here again.
        /// </summary>
        public List<Uri> ImportedByNamespace { get; } = [];

        /// <summary>
        /// Where each root is read from, in the order of the roots. Once the closure is read,
        /// each is the one document of its group.
        /// </summary>
        public IReadOnlyList<Uri> MappedRoots { get; private set; } = [];

        /// <summary>Refuses a source whose URI cannot be used, whether or not anything refers to it.</summary>
        public void CheckSources()
        {
            foreach (var source in _sources.Values)
                RequireHostUri(source.Uri);
        }

        /// <summary>The document that a location stood for when the closure was read, or null.</summary>
        public Uri? Resolved(Uri baseUri, string location) => _links.GetValueOrDefault((baseUri.AbsoluteUri, location));

        /// <summary>
        /// The document a reference names: the catalog is asked about the location as it is
        /// written, then about the absolute URI it resolves to against <paramref name="baseUri"/>.
        /// What the catalog chooses is used or fails; nothing else is tried.
        /// </summary>
        private Link TryResolve(Uri baseUri, int baseLength, string location, CancellationToken cancellationToken,
            out Uri? target)
        {
            target = null;
            if (location.Length > AddressAllowance.MaxLength)
                return Link.OverLimit;
            var selected = _options.Catalog?.Select(location, _allowance, cancellationToken) ?? default;
            if (selected.Kind == SelectionKind.None)
            {
                var result = _allowance.TryMake(baseUri, baseLength, location, out var made, out _);
                if (result != AddressResult.Made)
                    return result == AddressResult.NotUri ? Link.NotUri : Link.OverLimit;
                selected = _options.Catalog?.Select(made!.AbsoluteUri, _allowance, cancellationToken) ?? default;
                if (selected.Kind == SelectionKind.None)
                    selected = new Selection(SelectionKind.Found, made);
            }
            return CheckSelected(selected, out target);
        }

        /// <summary>
        /// The document the catalog gives for an import that names only a namespace. Valid with
        /// no target when there is none.
        /// </summary>
        private Link TryResolveNamespace(string name, CancellationToken cancellationToken, out Uri? target)
        {
            target = null;
            if (_options.Catalog is null)
                return Link.Valid;
            if (name.Length > AddressAllowance.MaxLength)
                return Link.OverLimit;
            var selected = _options.Catalog.Select(name, _allowance, cancellationToken);
            return selected.Kind == SelectionKind.None ? Link.Valid : CheckSelected(selected, out target);
        }

        private static SchemaDiagnostic ErrorOf(Link link, string? location, Uri parent) => link == Link.NotUri
            ? new SchemaDiagnostic(SchemaSeverity.Error, $"The schema location '{location}' is not a URI.", parent.AbsoluteUri)
            : new SchemaDiagnostic(SchemaSeverity.Error, MessageOf(link), link == Link.OverLimit ? null : parent.AbsoluteUri);

        /// <summary>The error for equal addresses whose documents differ. It names no address.</summary>
        internal const string EqualAddressesMessage =
            "The schema has addresses that the schema compiler cannot tell apart, for documents that are not the same.";

        private SchemaDiagnostic TooManyDocuments() => new(SchemaSeverity.Error,
            $"The schema is made of more than {_options.MaxDocuments} documents; it is not loaded.");

        /// <summary>
        /// Adds a document that has not been asked for. False when there are too many, which is
        /// an error, and then nothing more is read. A schema that is within the limit reads every
        /// document that is added here, so it does not matter to it that they are counted now.
        /// </summary>
        private bool TryEnqueue(Queue<DocumentRequest> pending, DocumentRequest request)
        {
            if (_asked.Contains(request.Uri.AbsoluteUri))
                return true;
            if (_asked.Count >= _options.MaxDocuments)
            {
                Errors.Add(TooManyDocuments());
                return false;
            }
            _asked.Add(request.Uri.AbsoluteUri);
            pending.Enqueue(request);
            return true;
        }

        /// <param name="roots">The roots as the caller gives them.</param>
        /// <param name="requested">Their <see cref="CanonicalRoots"/>.</param>
        /// <param name="cancellationToken">Looked at between documents and between links.</param>
        public async ValueTask ReadAsync(Uri[] roots, Uri[] requested, CancellationToken cancellationToken)
        {
            var (mapped, distinct) = RootRequests(roots, requested, _options, cancellationToken);
            MappedRoots = mapped;
            var pending = new Queue<DocumentRequest>();
            foreach (var root in distinct)
                if (!TryEnqueue(pending, root))
                    return;

            while (pending.TryDequeue(out var request))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_documents.Count >= _options.MaxDocuments)
                {
                    Errors.Add(TooManyDocuments());
                    return;
                }
                var (bytes, overLimit) = await ReadOneAsync(request, cancellationToken).ConfigureAwait(false);
                if (overLimit)
                    return;
                if (bytes is null)
                    continue;
                // Checked as it was read; then, where it is written for XSD 1.1, as a 1.0 processor
                // is to see it. The references are taken from that second form: an include that
                // the document marks as 1.1-only is not part of this schema and is not fetched.
                if (Check(bytes, request, rewritten: false) is not { } references)
                    continue;
                if (_options.Xsd11Compatibility)
                {
                    var rewritten = Xsd11Compatibility.Apply(bytes, out var requiresXsd11);
                    if (requiresXsd11 is not null)
                    {
                        // Said here, in these words: the schema parser would report a missing
                        // root element, or an element "not supported in this context".
                        Errors.Add(new SchemaDiagnostic(SchemaSeverity.Error,
                            $"The schema document '{request.Uri.AbsoluteUri}' requires XSD 1.1: {requiresXsd11}. "
                            + "This processor uses the XSD 1.1 built-in types, but compiles schema documents as XSD 1.0: "
                            + "it reads only the parts that vc:minVersion and vc:maxVersion leave to an XSD 1.0 processor.",
                            request.Uri.AbsoluteUri));
                        continue;
                    }
                    if (!ReferenceEquals(rewritten, bytes))
                    {
                        bytes = rewritten;
                        if (Check(bytes, request, rewritten: true) is not { } rewrittenReferences)
                            continue;
                        references = rewrittenReferences;
                    }
                }
                _content[request.Uri.AbsoluteUri] = bytes;
                if (!TryAddReferences(references, request.Uri, pending, cancellationToken))
                    return;
            }

            if (Errors.Count == 0)
                UniteEqualAddresses(cancellationToken);
        }

        /// <summary>
        /// Addresses with different absolute URIs can still be equal as a <see cref="Uri"/>: they
        /// may differ only in a fragment, in the user name, or in the letter case of a Windows
        /// path. The documents of such addresses form a group. They must have the same content,
        /// and each location in them must stand for documents of one group, or it is an error.
        /// Then every link, root and import stands for the first document of its group.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The schema compiler finds the documents it has in hash tables, by their URI. Such a
        /// table takes one key for another only where their hash codes, without the sign, are the
        /// same and <see cref="Uri.Equals(object)"/> is true in one direction. That is what makes
        /// a group here, in either direction, and groups that share a document are one. So a
        /// lookup in such a table does not take two addresses that are given to the compiler for
        /// each other. Nothing here needs equality to be symmetric or transitive, or equal URIs to
        /// have one hash code.
        /// </para>
        /// <para>
        /// That is said of lookups in a hash table only. Where the compiler removes a schema, it
        /// also compares the addresses of included documents without a namespace by
        /// <see cref="Uri.Equals(object)"/> alone. That comparison is not covered.
        /// </para>
        /// <para>
        /// The content and the links are the same throughout a group, so following the same
        /// locations from any of its documents leads through the same content, also in a cycle.
        /// The compiler has for each group what it would have if every reference were spelled the
        /// same way. Every document that was read is still one of <see cref="Documents"/>.
        /// </para>
        /// <para>
        /// This is about the documents of this closure, and not about what a set that they are
        /// added to has already.
        /// </para>
        /// </remarks>
        private void UniteEqualAddresses(CancellationToken cancellationToken)
        {
            // An earlier document of the same group, or the document itself where it is the first.
            var earlier = new int[_documents.Count];
            int FirstOf(int document)
            {
                while (earlier[document] != document)
                    document = earlier[document] = earlier[earlier[document]];
                return document;
            }

            var united = false;
            var byHash = new Dictionary<int, List<int>>();
            for (var i = 0; i < earlier.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                earlier[i] = i;
                var uri = _documents[i].Uri;
                var hash = uri.GetHashCode() & 0x7FFFFFFF;
                if (!byHash.TryGetValue(hash, out var sameHash))
                {
                    sameHash = [];
                    byHash.Add(hash, sameHash);
                }
                foreach (var other in sameHash)
                {
                    var otherUri = _documents[other].Uri;
                    if (!uri.Equals(otherUri) && !otherUri.Equals(uri))
                        continue;
                    var (one, two) = (FirstOf(i), FirstOf(other));
                    earlier[Math.Max(one, two)] = Math.Min(one, two);
                    united = true;
                }
                sameHash.Add(i);
            }
            if (!united)
                return;

            var first = new Dictionary<string, Uri>(StringComparer.Ordinal);
            for (var i = 0; i < earlier.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var key = _documents[i].Uri.AbsoluteUri;
                var uri = _documents[FirstOf(i)].Uri;
                first.Add(key, uri);
                if (!_content[key].AsSpan().SequenceEqual(_content[uri.AbsoluteUri]))
                {
                    Errors.Add(new SchemaDiagnostic(SchemaSeverity.Error, EqualAddressesMessage));
                    return;
                }
            }
            foreach (var ((document, location), target) in _links)
            {
                // The same content has the same locations.
                if (!_links.TryGetValue((first[document].AbsoluteUri, location), out var expected))
                    throw new InvalidOperationException("Two schema documents with the same content have different locations.");
                if (!ReferenceEquals(first[target.AbsoluteUri], first[expected.AbsoluteUri]))
                {
                    Errors.Add(new SchemaDiagnostic(SchemaSeverity.Error, EqualAddressesMessage));
                    return;
                }
            }

            foreach (var link in _links.Keys.ToArray())
                _links[link] = first[_links[link].AbsoluteUri];
            MappedRoots = MappedRoots.Select(root => first[root.AbsoluteUri]).ToArray();
            for (var i = 0; i < ImportedByNamespace.Count; i++)
                ImportedByNamespace[i] = first[ImportedByNamespace[i].AbsoluteUri];
        }

        /// <summary>Adds what one document refers to. False when nothing more is to be read, which is an error.</summary>
        private bool TryAddReferences(List<(string? Location, string? Namespace)> references, Uri parent,
            Queue<DocumentRequest> pending, CancellationToken cancellationToken)
        {
            var key = parent.AbsoluteUri;
            var parentLength = AddressAllowance.LengthOf(parent);
            foreach (var (location, importedNamespace) in references)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Uri? target;
                Link link;
                if (location is null)
                {
                    // An import with a namespace and no location: the catalog may know one.
                    link = TryResolveNamespace(importedNamespace!, cancellationToken, out target);
                    if (link == Link.Valid && target is null)
                        continue;
                }
                else
                {
                    if (_links.ContainsKey((key, location)))
                        continue; // its document has been added
                    link = TryResolve(parent, parentLength, location, cancellationToken, out target);
                }

                if (link != Link.Valid)
                {
                    Errors.Add(ErrorOf(link, location, parent));
                    if (link == Link.OverLimit)
                        return false;
                    continue;
                }
                // Where this ends the reading there is an error, and the links are not used.
                if (location is not null)
                    _links.Add((key, location), target!);
                var own = new SchemaDocumentRequest(target!, location ?? importedNamespace!, parent);
                if (!TryEnqueue(pending, new DocumentRequest(target!, own)))
                    return false;
                if (location is null && _imported.Add(target!.AbsoluteUri))
                    ImportedByNamespace.Add(target);
            }
            return true;
        }

        /// <summary>
        /// Reads one document. Where there is none, that is an error. Where that is because of a
        /// size limit, nothing more is read.
        /// </summary>
        private async ValueTask<(byte[]? Bytes, bool OverLimit)> ReadOneAsync(DocumentRequest document,
            CancellationToken cancellationToken)
        {
            var request = document.Own;
            var uri = document.Uri;
            Stream content;
            string version;
            if (_sources.TryGetValue(uri.AbsoluteUri, out var source))
            {
                content = await source.OpenAsync(cancellationToken).ConfigureAwait(false);
                version = source.Version;
            }
            else if (await _gate.OpenAsync(request, cancellationToken).ConfigureAwait(false) is { } opened)
            {
                content = opened.Content;
                version = opened.Version;
            }
            else
            {
                // The location as it was written, and the document that wrote it: nothing a gate
                // resolved it to. Refused and absent read the same.
                Errors.Add(new SchemaDiagnostic(SchemaSeverity.Error,
                    $"The schema document '{request.Location}' is not available: no source supplies it and the access gate does not admit it.",
                    request.Referrer?.AbsoluteUri));
                return (null, false);
            }

            await using (content.ConfigureAwait(false))
            {
                // At most one byte more than the limit is taken from a stream, whatever it claims to hold.
                var (result, bytes) = await _reads.ReadAsync(content, cancellationToken).ConfigureAwait(false);
                if (result != ReadResult.Complete)
                {
                    Errors.Add(new SchemaDiagnostic(SchemaSeverity.Error,
                        result == ReadResult.DocumentTooLarge
                            ? $"The schema document '{request.Location}' is larger than the limit of {_options.MaxDocumentBytes} bytes for one document."
                            : $"The schema's documents come to more than the limit of {_options.MaxTotalBytes} bytes.",
                        request.Referrer?.AbsoluteUri));
                    return (null, true);
                }
                _allowance.AddRead(bytes.Length);
                _documents.Add(new SchemaDocumentVersion(uri, version));
                _requests[uri.AbsoluteUri] = new SchemaDocumentRequest(uri, request.Location, request.Referrer);
                if (source is not null)
                    _sourceDocuments.Add(uri.AbsoluteUri);
                return (bytes, false);
            }
        }

        /// <summary>
        /// One linear pass over a document's markup, before any schema parser sees it: well-formed,
        /// no document type declaration, no deeper than <see cref="MaxNestingDepth"/>, and the
        /// locations it refers to. Null when it is not all of that, which is an error, with the
        /// same rule for a root and for any other document. Nothing more is done with it then.
        /// </summary>
        private List<(string? Location, string? Namespace)>? Check(byte[] document, DocumentRequest checkedDocument,
            bool rewritten)
        {
            var request = checkedDocument.Own;
            var source = checkedDocument.Uri.AbsoluteUri;
            var locations = new List<(string?, string?)>();
            // Parse, not Ignore: Ignore skips the declaration without reporting it. Nothing is
            // resolved and no entity is expanded, since reading stops at the declaration itself.
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null };
            try
            {
                using var xml = XmlReader.Create(new MemoryStream(document, writable: false), settings, source);
                while (xml.Read())
                {
                    if (xml.NodeType == XmlNodeType.DocumentType)
                    {
                        Errors.Add(new SchemaDiagnostic(SchemaSeverity.Error,
                            $"The schema document '{request.Location}' has a document type declaration, which a schema document must not have.",
                            source));
                        return null;
                    }
                    if (xml.NodeType != XmlNodeType.Element)
                        continue;
                    if (xml.Depth >= MaxNestingDepth)
                    {
                        Errors.Add(new SchemaDiagnostic(SchemaSeverity.Error,
                            $"The schema document '{request.Location}' nests elements more than {MaxNestingDepth} levels deep; it is not loaded.",
                            source));
                        return null;
                    }
                    // References are children of xs:schema.
                    if (xml.Depth == 1 && xml.NamespaceURI == XsdNamespace
                        && xml.LocalName is "include" or "import" or "redefine")
                    {
                        if (xml.GetAttribute("schemaLocation") is { Length: > 0 } location)
                            locations.Add((location, null));
                        else if (xml.LocalName == "import" && xml.GetAttribute("namespace") is { Length: > 0 } importedNamespace)
                            locations.Add((null, importedNamespace));
                    }
                }
            }
            catch (XmlException ex)
            {
                // A position in the rewritten form would not be one in the document.
                Errors.Add(rewritten
                    ? new SchemaDiagnostic(SchemaSeverity.Error,
                        "The schema document is not well-formed XML after its XSD 1.1 changes.", source)
                    : new SchemaDiagnostic(SchemaSeverity.Error, ex.Message, source, ex.LineNumber, ex.LinePosition));
                return null;
            }
            return locations;
        }
    }

    /// <summary>
    /// Gives the schema compiler the documents that were read, by the links they were read by,
    /// and nothing else. What is thrown here may not reach the caller of the compiler, so what
    /// it is refused is kept in <see cref="NotLoaded"/>, and any other exception is kept for
    /// <see cref="Run"/> to throw.
    /// </summary>
    internal sealed class LoadedOnlyResolver(Closure closure, XmlSchemaSet set) : XmlResolver
    {
        internal const string NotLoadedMessage =
            "The schema refers to a document that was not read with the rest of the schema; nothing is fetched while compiling.";

        private Exception? _refusal;
        private ExceptionDispatchInfo? _failure;

        /// <summary>The first refusal, as an error, or nothing.</summary>
        public List<SchemaDiagnostic> NotLoaded { get; } = [];

        /// <summary>
        /// Runs one step of the compiler. An exception that was kept is thrown, as the same
        /// object, whether the step ends normally or throws something else.
        /// </summary>
        public void Run(Action step)
        {
            try
            {
                step();
            }
            catch
            {
                _failure?.Throw();
                throw;
            }
            _failure?.Throw();
        }

        public override Uri ResolveUri(Uri? baseUri, string? relativeUri)
            => Guard(() => baseUri is not null && relativeUri is not null
                ? closure.Resolved(baseUri, relativeUri) ?? throw Refuse()
                : throw Refuse());

        public override object? GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn)
            => Guard<object>(() =>
            {
                ArgumentNullException.ThrowIfNull(absoluteUri);
                return Open(closure.Content(absoluteUri) ?? throw Refuse(), absoluteUri.AbsoluteUri);
            });

        /// <summary>
        /// A reader, and not the stream, so that the document's base is exactly the URI it was
        /// read under. The compiler closes the reader, which closes the stream.
        /// </summary>
        private XmlReader Open(MemoryStream content, string uri)
        {
            XmlReader? reader = null;
            try
            {
                reader = XmlReader.Create(content, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    NameTable = set.NameTable, // names are compared by reference
                    CloseInput = true,
                }, uri);
                return reader;
            }
            finally
            {
                if (reader is null)
                    content.Dispose();
            }
        }

        private XmlException Refuse()
        {
            if (NotLoaded.Count == 0)
                NotLoaded.Add(new SchemaDiagnostic(SchemaSeverity.Error, NotLoadedMessage));
            var refusal = new XmlException(NotLoadedMessage);
            _refusal = refusal;
            return refusal;
        }

        private T Guard<T>(Func<T> action)
        {
            try
            {
                return action();
            }
            catch (Exception ex) when (!ReferenceEquals(ex, _refusal))
            {
                _failure ??= ExceptionDispatchInfo.Capture(ex);
                throw;
            }
        }
    }
}
