using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace PhoenixmlDb.Core.Schema;

/// <summary>
/// An OASIS XML Catalog (XML Catalogs 1.1): a table that says where the document a URI names is
/// really to be read from. A schema that refers to <c>http://www.w3.org/2001/xml.xsd</c> can so be
/// compiled from a local copy, with nothing fetched from the network.
/// </summary>
/// <remarks>
/// <para>
/// Every entry of the specification is supported: <c>uri</c>, <c>system</c>, <c>public</c>,
/// <c>rewriteURI</c>, <c>rewriteSystem</c>, <c>uriSuffix</c>, <c>systemSuffix</c>,
/// <c>delegateURI</c>, <c>delegateSystem</c>, <c>delegatePublic</c>, <c>group</c>,
/// <c>nextCatalog</c>, with <c>xml:base</c> and <c>prefer</c> where they apply. Names are
/// compared after the normalization the specification gives (§6.3, §6.4): characters a URI may
/// not hold are percent-encoded, and a <c>urn:publicid:</c> name is read as the public
/// identifier it stands for.
/// </para>
/// <para>
/// A catalog that an entry delegates to is read when the catalog is loaded, with the rest, and
/// not when a name is first looked up: a loaded catalog does not change and reads nothing.
/// </para>
/// <para>
/// A catalog only renames. What it maps a URI to is then read like any other document, from a
/// supplied <see cref="SchemaSource"/> or through the <see cref="ISchemaAccessGate"/>, which sees
/// the mapped URI. The catalog files themselves, and every <c>nextCatalog</c>, are read the same
/// way when the catalog is loaded; one that cannot be read fails the load.
/// </para>
/// <para>
/// An address may have at most 65,519 characters. One load may make addresses of about
/// 16.8 million characters in all, and 4 more for each byte it reads; each address also counts as
/// 64 more. Past a limit the load fails. It also fails where the address of a catalog file or of
/// a supplied source cannot be made again from its own text. These limits are not a limit on
/// memory or on time.
/// </para>
/// <para>
/// A catalog file may have a document type declaration, as most do. It is skipped: nothing is
/// fetched for it and no entity it declares is used.
/// </para>
/// </remarks>
public sealed class XmlCatalog
{
    private const string CatalogNamespace = "urn:oasis:names:tc:entity:xmlns:xml:catalog";
    private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";

    /// <summary>
    /// The most catalog files one load reads: those that are asked for, and those they lead to
    /// through <c>nextCatalog</c> and delegation. A file that is reached again counts once.
    /// </summary>
    public const int MaxCatalogFiles = 64;

    private enum Kind
    {
        Uri,
        System,
        Public,
        RewriteUri,
        RewriteSystem,
        UriSuffix,
        SystemSuffix,
        DelegateUri,
        DelegateSystem,
        DelegatePublic,
    }

    /// <summary>
    /// One entry. <see cref="PreferPublic"/> is the <c>prefer</c> setting in force where it
    /// stands. A delegate entry has the catalogs it names in <see cref="Delegated"/> and no
    /// target. <see cref="Refused"/> is true for a target that is used as it is and has no
    /// canonical form. Nothing changes once the catalog is made.
    /// </summary>
    private sealed class Entry(Kind kind, string match, Uri? target, bool preferPublic, bool refused)
    {
        public Kind Kind { get; } = kind;
        public string Match { get; } = match;
        public Uri? Target { get; } = target;
        public bool PreferPublic { get; } = preferPublic;
        public bool Refused { get; } = refused;
        public Tree? Delegated { get; set; }
    }

    /// <summary>One catalog file. It is parsed once, and shared by every tree it is part of.</summary>
    private sealed class CatalogFile(Uri uri)
    {
        public Uri Uri { get; } = uri;
        public List<Entry> Entries { get; } = [];

        /// <summary>The catalogs its delegate entries name, each once, where it is first named. Empty once the load is done.</summary>
        public List<(Uri Uri, string Location)> Delegates { get; } = [];

        /// <summary>The catalogs it names as next, each once, where it is first named. Empty once the load is done.</summary>
        public List<(Uri Uri, string Location)> Next { get; } = [];

        /// <summary>Every delegate entry, with the URI of the catalog it names. Empty once the load is done.</summary>
        public List<(Entry Entry, string Key)> Connect { get; } = [];
    }

    /// <summary>
    /// The files one lookup consults, in order: a file's own entries are all tried before any
    /// file it names as next. There is one for the catalogs that were asked for, and one for each
    /// catalog that an entry delegates to.
    /// </summary>
    private sealed class Tree
    {
        public List<CatalogFile> Files { get; } = [];
    }

    /// <summary>How deep one lookup follows delegation; a catalog that delegates to itself ends there.</summary>
    private const int MaxDelegationDepth = 16;

    private readonly Tree _top;

    private XmlCatalog(Tree top, IReadOnlyList<SchemaDocumentVersion> documents)
    {
        _top = top;
        Documents = documents;
        Identity = IdentityOf(top);
    }

    /// <summary>
    /// A hash of what the catalog says. The trees are numbered in the order they are found, from
    /// the top one. The hash is of how many there are and, for each, of how many files it has and
    /// their hashes. A file's hash is of what its entries say; a delegate entry says the number of
    /// its tree. A target is in it as its absolute URI and as it is spelled, since a lookup gives
    /// it as it is spelled, and what it takes from an allowance goes by the longer of the two.
    /// Each file is looked at once for the numbers and once for its hash, however many trees it is
    /// part of.
    /// </summary>
    private static string IdentityOf(Tree top)
    {
        var trees = new List<Tree> { top };
        var numbers = new Dictionary<Tree, int> { [top] = 0 };
        var found = new HashSet<CatalogFile>();
        for (var i = 0; i < trees.Count; i++)
        {
            foreach (var file in trees[i].Files)
            {
                if (!found.Add(file))
                    continue; // it names no tree that has no number yet
                foreach (var entry in file.Entries)
                    if (entry.Delegated is { } tree && numbers.TryAdd(tree, trees.Count))
                        trees.Add(tree);
            }
        }

        var hashes = new Dictionary<CatalogFile, byte[]>();
        foreach (var file in found)
            hashes.Add(file, HashOf(file, numbers));

        using var all = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        SchemaHash.Append(all, trees.Count);
        foreach (var tree in trees)
        {
            SchemaHash.Append(all, tree.Files.Count);
            foreach (var file in tree.Files)
                all.AppendData(hashes[file]);
        }
        return "catalog2:" + Convert.ToHexString(all.GetHashAndReset());
    }

    private static byte[] HashOf(CatalogFile file, Dictionary<Tree, int> numbers)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        SchemaHash.Append(hash, file.Entries.Count);
        foreach (var entry in file.Entries)
        {
            SchemaHash.Append(hash, (int)entry.Kind);
            SchemaHash.Append(hash, entry.Match);
            // What may be absent follows a 1, or is a 0 alone.
            SchemaHash.Append(hash, entry.Target is null ? 0 : 1);
            if (entry.Target is { } target)
            {
                SchemaHash.Append(hash, target.AbsoluteUri);
                SchemaHash.Append(hash, target.OriginalString);
            }
            SchemaHash.Append(hash, entry.Refused ? 1 : 0);
            SchemaHash.Append(hash, entry.PreferPublic ? 1 : 0);
            SchemaHash.Append(hash, entry.Delegated is null ? 0 : 1);
            if (entry.Delegated is { } tree)
                SchemaHash.Append(hash, numbers[tree]);
        }
        return hash.GetHashAndReset();
    }

    /// <summary>A catalog with no entries.</summary>
    public static XmlCatalog Empty { get; } = new(new Tree(), []);

    /// <summary>
    /// Names what the catalog says, and part of what a cached schema is found by. It is derived
    /// from the whole structure: which files there are and in what order, which of them entries
    /// delegate to and which of those are shared, and each file's entries in order. An entry
    /// counts with its settings, with how its target is spelled, and with whether that target can
    /// be used as it is. Two catalogs have the same identity where all of that is the same. The
    /// same entries alone are not enough, for example where they are in other files. Its form can
    /// change from one version to another.
    /// </summary>
    public string Identity { get; }

    /// <summary>The catalog files that were read, each with the version read.</summary>
    public IReadOnlyList<SchemaDocumentVersion> Documents { get; }

    /// <summary>
    /// Where the document named by <paramref name="uri"/> is to be read from, or null when the
    /// catalog says nothing about it. The <c>uri</c> entries are tried, then the <c>system</c>
    /// ones; in each, an exact name before the longest matching rewrite prefix before the longest
    /// matching suffix before delegation. A file's entries are all tried before the files it
    /// names as next. A <c>urn:publicid:</c> name is looked up as a public identifier.
    /// </summary>
    public Uri? ResolveUri(string uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        return FindUri(uri, compile: false, null, CancellationToken.None).Target;
    }

    /// <summary>
    /// <see cref="ResolveUri"/> for the schema compiler. Where the lookup chooses a rewrite that
    /// makes no URI, it ends there, and nothing else is tried. What it finds takes from
    /// <paramref name="allowance"/>, when there is one.
    /// </summary>
    internal Selection Select(string name, AddressAllowance? allowance, CancellationToken cancellationToken)
        => FindUri(name, compile: true, allowance, cancellationToken);

    /// <summary>Where the document with the public identifier <paramref name="publicId"/> is to be read from, or null.</summary>
    public Uri? ResolvePublic(string publicId)
    {
        ArgumentNullException.ThrowIfNull(publicId);
        return FindPublic(NormalizePublicId(UnwrapPublicIdUrn(publicId) ?? publicId), hasSystemId: false,
            compile: false, null, CancellationToken.None).Target;
    }

    /// <summary>
    /// Where an external identifier is to be read from (XML Catalogs §7.1.2), or null. The system
    /// identifier is looked up first. The public identifier is looked up after it, in the
    /// <c>public</c> and <c>delegatePublic</c> entries that <c>prefer="public"</c> is in force
    /// for; when there is no system identifier, in all of them.
    /// </summary>
    /// <param name="publicId">The public identifier, or null.</param>
    /// <param name="systemId">The system identifier, or null.</param>
    public Uri? ResolveExternalIdentifier(string? publicId, string? systemId)
    {
        // A urn:publicid: system identifier is a public identifier, and takes the place of one
        // that says something else (§7.1.1).
        if (systemId is not null && UnwrapPublicIdUrn(systemId) is { } fromSystem)
        {
            publicId = fromSystem;
            systemId = null;
        }
        if (publicId is not null && UnwrapPublicIdUrn(publicId) is { } unwrapped)
            publicId = unwrapped;

        if (systemId is not null && FindName(NormalizeUri(systemId), uriEntries: false, compile: false, null,
            CancellationToken.None).Target is { } bySystem)
            return bySystem;
        return publicId is null ? null : FindPublic(NormalizePublicId(publicId), systemId is not null,
            compile: false, null, CancellationToken.None).Target;
    }

    private Selection FindUri(string uri, bool compile, AddressAllowance? allowance, CancellationToken cancellationToken)
    {
        // What a urn:publicid: name stands for is looked up as ResolvePublic does, which can
        // itself be one.
        if (UnwrapPublicIdUrn(uri) is { } publicId)
            return FindPublic(NormalizePublicId(UnwrapPublicIdUrn(publicId) ?? publicId), hasSystemId: false, compile,
                allowance, cancellationToken);
        var name = NormalizeUri(uri);
        var found = FindName(name, uriEntries: true, compile, allowance, cancellationToken);
        return found.Kind == SelectionKind.None
            ? FindName(name, uriEntries: false, compile, allowance, cancellationToken)
            : found;
    }

    /// <summary>One kind of name: a URI or a system identifier.</summary>
    private Selection FindName(string name, bool uriEntries, bool compile, AddressAllowance? allowance,
        CancellationToken cancellationToken)
        => (uriEntries
            ? new Search(name, Kind.Uri, Kind.RewriteUri, Kind.UriSuffix, Kind.DelegateUri, compile, allowance, cancellationToken)
            : new Search(name, Kind.System, Kind.RewriteSystem, Kind.SystemSuffix, Kind.DelegateSystem, compile, allowance, cancellationToken))
            .Find(_top, hasSystemId: false, 0);

    private Selection FindPublic(string publicId, bool hasSystemId, bool compile, AddressAllowance? allowance,
        CancellationToken cancellationToken)
        => new Search(publicId, Kind.Public, null, null, Kind.DelegatePublic, compile, allowance, cancellationToken)
            .Find(_top, hasSystemId, 0);

    /// <summary>
    /// What one file or one tree says about a name: a result, or the trees to ask in its place,
    /// in order. With neither, the files after it are asked.
    /// </summary>
    private readonly record struct Step(Selection Result, List<Tree>? Children = null);

    /// <summary>
    /// One pass over the catalog for one name. A file whose delegate entries match the name ends
    /// the lookup in its tree: the answer is what the catalogs they name say, and the files after
    /// it are not asked.
    /// </summary>
    /// <remarks>
    /// What a file says, and what a tree says, does not depend on how it was reached, so each is
    /// worked out once. What is found below a tree depends on its depth too, since delegation
    /// ends at <see cref="MaxDelegationDepth"/>: a tree that found nothing is not asked again at
    /// that depth, but may be at another. Remembering it without its depth could change the
    /// target that is chosen.
    /// </remarks>
    private sealed class Search(string name, Kind exact, Kind? rewrite, Kind? suffix, Kind delegating,
        bool compile, AddressAllowance? allowance, CancellationToken cancellationToken)
    {
        private readonly Dictionary<(CatalogFile File, bool HasSystemId), Step> _files = new();
        private readonly Dictionary<(Tree Tree, bool HasSystemId), Step> _trees = new();
        private readonly HashSet<(Tree Tree, int Depth)> _failed = new();

        public Selection Find(Tree tree, bool hasSystemId, int depth)
        {
            if (depth > MaxDelegationDepth || _failed.Contains((tree, depth)))
                return default;
            var step = StepOf(tree, hasSystemId);
            if (step.Children is null)
                return step.Result;
            foreach (var child in step.Children)
            {
                // A delegated catalog is asked about a public identifier alone.
                var found = Find(child, hasSystemId: false, depth + 1);
                if (found.Kind != SelectionKind.None)
                    return found;
            }
            _failed.Add((tree, depth));
            return default;
        }

        private Step StepOf(Tree tree, bool hasSystemId)
        {
            if (_trees.TryGetValue((tree, hasSystemId), out var step))
                return step;
            foreach (var file in tree.Files)
            {
                if (!_files.TryGetValue((file, hasSystemId), out step))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    step = StepOf(file, hasSystemId);
                    _files.Add((file, hasSystemId), step);
                }
                if (step.Children is not null || step.Result.Kind != SelectionKind.None)
                    break;
            }
            _trees.Add((tree, hasSystemId), step);
            return step;
        }

        /// <summary>
        /// An exact name, then the longest rewrite prefix, then the longest suffix, then the
        /// delegates. Of two that are equally long, the first wins.
        /// </summary>
        private Step StepOf(CatalogFile file, bool hasSystemId)
        {
            Entry? start = null;
            Entry? end = null;
            // The best entry for each tree: asking one again at the same depth finds nothing more.
            Dictionary<Tree, (int Length, int Index)>? delegates = null;
            for (var i = 0; i < file.Entries.Count; i++)
            {
                var entry = file.Entries[i];
                if (entry.Kind == exact)
                {
                    if (entry.Match == name && (entry.PreferPublic || !hasSystemId))
                        return new Step(Direct(entry));
                }
                else if (entry.Kind == rewrite)
                {
                    if ((start is null || entry.Match.Length > start.Match.Length)
                        && name.StartsWith(entry.Match, StringComparison.Ordinal))
                        start = entry;
                }
                else if (entry.Kind == suffix)
                {
                    if ((end is null || entry.Match.Length > end.Match.Length)
                        && name.EndsWith(entry.Match, StringComparison.Ordinal))
                        end = entry;
                }
                else if (entry.Kind == delegating && (entry.PreferPublic || !hasSystemId)
                    && name.StartsWith(entry.Match, StringComparison.Ordinal))
                {
                    delegates ??= new();
                    if (!delegates.TryGetValue(entry.Delegated!, out var best) || entry.Match.Length > best.Length)
                        delegates[entry.Delegated!] = (entry.Match.Length, i);
                }
            }

            if (start is not null)
            {
                var rewritten = Rewrite(start);
                if (compile || rewritten.Kind != SelectionKind.NotUri)
                    return new Step(rewritten);
                // The public lookup goes on with the delegates, and does not try the suffixes.
            }
            else if (end is not null)
            {
                return new Step(Direct(end));
            }
            return new Step(default, delegates?.OrderByDescending(d => d.Value.Length).ThenBy(d => d.Value.Index)
                .Select(d => d.Key).ToList());
        }

        private Selection Direct(Entry entry)
            => allowance is null
                || allowance.TryCharge(AddressAllowance.PerAddress + AddressAllowance.LengthOf(entry.Target!))
                ? new Selection(SelectionKind.Found, entry.Target)
                : new Selection(SelectionKind.OverLimit);

        /// <summary>The rest of the name is appended to the rewrite target as written.</summary>
        private Selection Rewrite(Entry entry)
        {
            var target = entry.Target!.AbsoluteUri;
            var expected = (long)target.Length + name.Length - entry.Match.Length;
            if (expected > AddressAllowance.MaxLength)
                return new Selection(SelectionKind.NotUri);
            if (allowance is not null && !allowance.TryCharge(AddressAllowance.PerAddress + expected))
                return new Selection(SelectionKind.OverLimit);
            if (!Uri.TryCreate(string.Concat(target, name.AsSpan(entry.Match.Length)), UriKind.Absolute, out var made))
                return new Selection(SelectionKind.NotUri);
            var actual = AddressAllowance.LengthOf(made);
            if (actual > AddressAllowance.MaxLength)
                return new Selection(SelectionKind.NotUri);
            return actual > expected && allowance is not null && !allowance.TryCharge(actual - expected)
                ? new Selection(SelectionKind.OverLimit)
                : new Selection(SelectionKind.Found, made);
        }
    }

    /// <summary>
    /// A system identifier or URI as it is compared (XML Catalogs §6.3): each character a URI
    /// may not hold is replaced by the percent-encoding of its UTF-8 bytes. A percent sign is
    /// left as it is, so a name that is already encoded is not encoded again.
    /// </summary>
    internal static string NormalizeUri(string uri)
    {
        StringBuilder? normalized = null;
        Span<byte> utf8 = stackalloc byte[4];
        for (var i = 0; i < uri.Length; i++)
        {
            var c = uri[i];
            var keep = c is > ' ' and < (char)0x7F && c is not ('"' or '<' or '>' or '\\' or '^' or '`' or '{' or '|' or '}');
            if (keep)
            {
                normalized?.Append(c);
                continue;
            }
            normalized ??= new StringBuilder(uri.Length + 12).Append(uri, 0, i);
            var rune = char.IsHighSurrogate(c) && i + 1 < uri.Length && char.IsLowSurrogate(uri[i + 1])
                ? new Rune(c, uri[++i])
                : Rune.TryCreate(c, out var single) ? single : Rune.ReplacementChar;
            var length = rune.EncodeToUtf8(utf8);
            for (var b = 0; b < length; b++)
                normalized.Append('%').Append(utf8[b].ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
        }
        return normalized?.ToString() ?? uri;
    }

    /// <summary>
    /// The public identifier a <c>urn:publicid:</c> name stands for (XML Catalogs §6.4), or null
    /// when the name is not one.
    /// </summary>
    internal static string? UnwrapPublicIdUrn(string name)
    {
        const string prefix = "urn:publicid:";
        if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return null;
        var urn = name.AsSpan(prefix.Length);
        var text = new StringBuilder(urn.Length);
        for (var i = 0; i < urn.Length; i++)
        {
            var c = urn[i];
            if (c == '%' && i + 2 < urn.Length)
            {
                var replaced = urn.Slice(i + 1, 2).ToString().ToUpperInvariant() switch
                {
                    "2B" => '+',
                    "3A" => ':',
                    "2F" => '/',
                    "3B" => ';',
                    "27" => '\'',
                    "3F" => '?',
                    "23" => '#',
                    "25" => '%',
                    _ => '\0',
                };
                if (replaced != '\0')
                {
                    text.Append(replaced);
                    i += 2;
                    continue;
                }
            }
            switch (c)
            {
                case '+': text.Append(' '); break;
                case ':': text.Append("//"); break;
                case ';': text.Append("::"); break;
                default: text.Append(c); break;
            }
        }
        return NormalizePublicId(text.ToString());
    }

    /// <summary>Public identifiers compare with their white space normalized (XML Catalogs §6.2).</summary>
    private static string NormalizePublicId(string publicId)
        => string.Join(' ', publicId.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Loads the catalog files at <paramref name="catalogs"/> and every catalog they name as next.</summary>
    /// <param name="catalogs">The absolute URIs of the catalog files, in the order they are consulted.</param>
    /// <param name="gate">Reads every catalog file that <paramref name="sources"/> does not supply.</param>
    /// <param name="sources">Catalog files the host supplies, each named by its URI.</param>
    /// <param name="limits">The size limits for what is read; <see cref="SchemaCompileOptions.Default"/> when null.</param>
    /// <param name="cancellationToken">Given to the gate and the sources.</param>
    /// <exception cref="SchemaCompilationException">
    /// A catalog file is not available, is too large, is not well-formed, or there are more than
    /// <see cref="MaxCatalogFiles"/> of them; or an address is too long, is refused, or is past
    /// what one load allows.
    /// </exception>
    public static ValueTask<XmlCatalog> LoadAsync(IEnumerable<Uri> catalogs, ISchemaAccessGate gate,
        IEnumerable<SchemaSource>? sources = null, SchemaCompileOptions? limits = null,
        CancellationToken cancellationToken = default)
        => LoadWithAsync(catalogs, gate, sources, limits, new AddressAllowance(), cancellationToken);

    /// <summary>The load, with the allowance it takes its addresses from.</summary>
    internal static async ValueTask<XmlCatalog> LoadWithAsync(IEnumerable<Uri> catalogs, ISchemaAccessGate gate,
        IEnumerable<SchemaSource>? sources, SchemaCompileOptions? limits, AddressAllowance allowance,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(catalogs);
        ArgumentNullException.ThrowIfNull(gate);
        var options = limits ?? SchemaCompileOptions.Default;
        var supplied = new Dictionary<string, SchemaSource>(StringComparer.Ordinal);
        foreach (var source in sources ?? [])
        {
            // Each is checked, also one that a later source replaces.
            RequireHostUri(source.Uri);
            supplied[source.Uri.AbsoluteUri] = source;
        }

        var loader = new Loader(gate, supplied, options, allowance, cancellationToken);
        foreach (var catalog in catalogs)
        {
            if (catalog is null || !catalog.IsAbsoluteUri)
                throw new ArgumentException($"A catalog needs an absolute URI; '{catalog}' is not one.", nameof(catalogs));
            await loader.LoadAsync(catalog).ConfigureAwait(false);
        }
        return loader.Finish();
    }

    /// <summary>The canonical form of a URI the host gives. A failure does not name it.</summary>
    private static Uri RequireHostUri(Uri uri)
        => SchemaUri.CanonicalHostUri(uri, out var tooLong)
            ?? throw AddressFailure(tooLong ? AddressAllowance.LimitMessage : SchemaUri.RefusedMessage, null);

    /// <summary>One load. Each file is read and parsed once.</summary>
    private sealed class Loader(ISchemaAccessGate gate, Dictionary<string, SchemaSource> supplied,
        SchemaCompileOptions options, AddressAllowance allowance, CancellationToken cancellationToken)
    {
        /// <summary>A file whose links are being followed, and how far.</summary>
        private sealed class Frame(CatalogFile file, Tree tree, HashSet<string> seen)
        {
            public CatalogFile File { get; } = file;
            public Tree Tree { get; } = tree;
            public HashSet<string> Seen { get; } = seen;
            public int NextDelegate { get; set; }
            public int NextCatalog { get; set; }
        }

        private readonly List<SchemaDocumentVersion> _documents = [];
        private readonly Dictionary<string, CatalogFile> _files = new(StringComparer.Ordinal);

        // A catalog that entries delegate to is one tree, shared by every entry that names it
        // (and by itself, where it delegates to itself).
        private readonly Dictionary<string, Tree> _trees = new(StringComparer.Ordinal);
        private readonly Stack<Frame> _stack = new();
        private readonly Tree _top = new();
        private readonly HashSet<string> _topSeen = new(StringComparer.Ordinal);
        private readonly ReadBudget _reads = new(options.MaxDocumentBytes, options.MaxTotalBytes);

        /// <summary>
        /// Loads one of the catalogs that were asked for, and all it leads to. Depth first: what
        /// a file delegates to, then its next catalogs, which so come right after it and before
        /// its siblings.
        /// </summary>
        public async ValueTask LoadAsync(Uri catalog)
        {
            // The gate is asked in the caller's words.
            await EnterAsync(RequireHostUri(catalog), new SchemaDocumentRequest(catalog, catalog.OriginalString, null),
                _top, _topSeen).ConfigureAwait(false);
            while (_stack.TryPeek(out var frame))
            {
                if (frame.NextDelegate < frame.File.Delegates.Count)
                {
                    var (uri, location) = frame.File.Delegates[frame.NextDelegate++];
                    if (_trees.ContainsKey(uri.AbsoluteUri))
                        continue;
                    var tree = new Tree();
                    _trees.Add(uri.AbsoluteUri, tree);
                    await EnterAsync(uri, new SchemaDocumentRequest(uri, location, frame.File.Uri), tree,
                        new HashSet<string>(StringComparer.Ordinal)).ConfigureAwait(false);
                }
                else if (frame.NextCatalog < frame.File.Next.Count)
                {
                    var (uri, location) = frame.File.Next[frame.NextCatalog++];
                    await EnterAsync(uri, new SchemaDocumentRequest(uri, location, frame.File.Uri), frame.Tree,
                        frame.Seen).ConfigureAwait(false);
                }
                else
                {
                    _stack.Pop();
                }
            }
        }

        /// <summary>Gives every delegate entry its tree, and makes the catalog.</summary>
        public XmlCatalog Finish()
        {
            foreach (var file in _files.Values)
            {
                foreach (var (entry, key) in file.Connect)
                    entry.Delegated = _trees[key];
                file.Connect.Clear();
                file.Delegates.Clear();
                file.Next.Clear();
            }
            return new XmlCatalog(_top, _documents);
        }

        private async ValueTask EnterAsync(Uri uri, SchemaDocumentRequest request, Tree tree, HashSet<string> seen)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = uri.AbsoluteUri;
            if (!seen.Add(key))
                return; // a catalog that is reached twice, or names itself, is consulted once
            if (!_files.TryGetValue(key, out var file))
            {
                var bytes = await ReadAsync(uri, request).ConfigureAwait(false);
                file = Parse(bytes, uri, request, allowance, cancellationToken);
                _files.Add(key, file);
            }
            tree.Files.Add(file);
            _stack.Push(new Frame(file, tree, seen));
        }

        private async ValueTask<byte[]> ReadAsync(Uri uri, SchemaDocumentRequest request)
        {
            if (_files.Count >= MaxCatalogFiles)
                throw Failure($"The catalog is made of more than {MaxCatalogFiles} files; it is not loaded.", request);

            Stream stream;
            string version;
            if (supplied.TryGetValue(uri.AbsoluteUri, out var source))
            {
                stream = await source.OpenAsync(cancellationToken).ConfigureAwait(false);
                version = source.Version;
            }
            else if (await gate.OpenAsync(request, cancellationToken).ConfigureAwait(false) is { } opened)
            {
                stream = opened.Content;
                version = opened.Version;
            }
            else
            {
                throw Failure($"The catalog '{request.Location}' is not available: no source supplies it and the access gate does not admit it.", request);
            }

            byte[] bytes;
            await using (stream.ConfigureAwait(false))
            {
                (var result, bytes) = await _reads.ReadAsync(stream, cancellationToken).ConfigureAwait(false);
                if (result != ReadResult.Complete)
                    throw Failure($"The catalog '{request.Location}' is larger than the limit for what one load may read.", request);
            }
            allowance.AddRead(bytes.Length);
            _documents.Add(new SchemaDocumentVersion(uri, version));
            return bytes;
        }
    }

    /// <summary>
    /// <see cref="LoadAsync"/> for a caller that cannot wait asynchronously; it blocks the calling
    /// thread until the gate and the sources have answered.
    /// </summary>
    public static XmlCatalog Load(IEnumerable<Uri> catalogs, ISchemaAccessGate gate,
        IEnumerable<SchemaSource>? sources = null, SchemaCompileOptions? limits = null)
    {
        var pending = LoadAsync(catalogs, gate, sources, limits, CancellationToken.None);
        return pending.IsCompletedSuccessfully ? pending.Result : pending.AsTask().GetAwaiter().GetResult();
    }

    private static SchemaCompilationException Failure(string message, SchemaDocumentRequest request)
        => new(message, [new SchemaDiagnostic(SchemaSeverity.Error, message, request.Referrer?.AbsoluteUri)]);

    /// <summary>A failure about an address. <paramref name="referrer"/> is a document that was accepted, or null.</summary>
    private static SchemaCompilationException AddressFailure(string message, Uri? referrer)
        => new(message, [new SchemaDiagnostic(SchemaSeverity.Error, message, referrer?.AbsoluteUri)]);

    /// <summary>
    /// Reads one catalog file's entries, the catalogs it names as next and those its entries
    /// delegate to. It calls nothing of the host's. An entry or a link whose address is missing
    /// or is not a URI is left out; one that is past a limit, and a link that is refused, fails
    /// the load.
    /// </summary>
    private static CatalogFile Parse(byte[] document, Uri uri, SchemaDocumentRequest request,
        AddressAllowance allowance, CancellationToken cancellationToken)
    {
        var file = new CatalogFile(uri);
        var delegateKeys = new HashSet<string>(StringComparer.Ordinal);
        var nextKeys = new HashSet<string>(StringComparer.Ordinal);
        // The declaration most catalog files carry is skipped, with nothing fetched for it.
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        // What is in force at each depth: xml:base and prefer, on the catalog, a group or an entry.
        var scopes = new Stack<(int Depth, Uri Base, int BaseLength, bool PreferPublic)>();
        scopes.Push((-1, uri, AddressAllowance.LengthOf(uri), true));

        (Uri Uri, int Length)? Make(Uri baseUri, int baseLength, string value)
        {
            var result = allowance.TryMake(baseUri, baseLength, value, out var made, out var length);
            if (result == AddressResult.OverLimit)
                throw AddressFailure(AddressAllowance.LimitMessage, null);
            return result == AddressResult.Made ? (made!, length) : null;
        }

        try
        {
            using var xml = XmlReader.Create(new MemoryStream(document, writable: false), settings);
            while (xml.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (xml.NodeType != XmlNodeType.Element)
                    continue;
                if (xml.Depth >= SchemaCompiler.MaxNestingDepth)
                    throw Failure($"The catalog '{request.Location}' nests elements too deeply; it is not loaded.", request);
                while (scopes.Peek().Depth >= xml.Depth)
                    scopes.Pop();
                var (_, baseUri, baseLength, preferPublic) = scopes.Peek();
                if (xml.GetAttribute("base", XmlNamespace) is { Length: > 0 } declared
                    && Make(baseUri, baseLength, declared) is { } rebased)
                    (baseUri, baseLength) = rebased;
                if (xml.NamespaceURI == CatalogNamespace && xml.LocalName is "catalog" or "group"
                    && xml.GetAttribute("prefer") is { } prefer)
                    preferPublic = prefer != "system";
                if (!xml.IsEmptyElement)
                    scopes.Push((xml.Depth, baseUri, baseLength, preferPublic));
                if (xml.NamespaceURI != CatalogNamespace)
                    continue;

                Uri? Target(string attribute)
                    => xml.GetAttribute(attribute) is { Length: > 0 } value ? Make(baseUri, baseLength, value)?.Uri : null;
                Uri? Link(string location)
                    => Make(baseUri, baseLength, location) is { } made
                        ? SchemaUri.Canonical(made.Uri) ?? throw AddressFailure(SchemaUri.RefusedMessage, uri)
                        : null;
                string Name(Kind kind, string match)
                    => kind is Kind.Public or Kind.DelegatePublic ? NormalizePublicId(match) : NormalizeUri(match);
                void Add(Kind kind, string matchAttribute, string targetAttribute)
                {
                    if (xml.GetAttribute(matchAttribute) is not { Length: > 0 } match || Target(targetAttribute) is not { } target)
                        return;
                    // A rewrite target is only the start of an address; what is made from it is checked then.
                    var refused = kind is not (Kind.RewriteUri or Kind.RewriteSystem) && SchemaUri.Canonical(target) is null;
                    // A name written as a urn:publicid: is an entry for that public identifier (§6.4).
                    if (kind is Kind.System or Kind.Uri && UnwrapPublicIdUrn(match) is { } publicId)
                        file.Entries.Add(new Entry(Kind.Public, publicId, target, preferPublic, refused));
                    else
                        file.Entries.Add(new Entry(kind, Name(kind, match), target, preferPublic, refused));
                }
                void Delegate(Kind kind, string matchAttribute)
                {
                    if (xml.GetAttribute(matchAttribute) is not { Length: > 0 } match
                        || xml.GetAttribute("catalog") is not { Length: > 0 } location || Link(location) is not { } target)
                        return;
                    var entry = new Entry(kind, Name(kind, match), null, preferPublic, refused: false);
                    file.Entries.Add(entry);
                    file.Connect.Add((entry, target.AbsoluteUri));
                    if (delegateKeys.Add(target.AbsoluteUri))
                        file.Delegates.Add((target, location));
                }

                switch (xml.LocalName)
                {
                    case "uri": Add(Kind.Uri, "name", "uri"); break;
                    case "system": Add(Kind.System, "systemId", "uri"); break;
                    case "public": Add(Kind.Public, "publicId", "uri"); break;
                    case "rewriteURI": Add(Kind.RewriteUri, "uriStartString", "rewritePrefix"); break;
                    case "rewriteSystem": Add(Kind.RewriteSystem, "systemIdStartString", "rewritePrefix"); break;
                    case "uriSuffix": Add(Kind.UriSuffix, "uriSuffix", "uri"); break;
                    case "systemSuffix": Add(Kind.SystemSuffix, "systemIdSuffix", "uri"); break;
                    case "delegateURI": Delegate(Kind.DelegateUri, "uriStartString"); break;
                    case "delegateSystem": Delegate(Kind.DelegateSystem, "systemIdStartString"); break;
                    case "delegatePublic": Delegate(Kind.DelegatePublic, "publicIdStartString"); break;
                    case "nextCatalog":
                        if (xml.GetAttribute("catalog") is { Length: > 0 } nextLocation && Link(nextLocation) is { } next
                            && nextKeys.Add(next.AbsoluteUri))
                            file.Next.Add((next, nextLocation));
                        break;
                }
            }
        }
        catch (XmlException ex)
        {
            throw new SchemaCompilationException($"The catalog '{request.Location}' is not well-formed: {ex.Message}",
                [new SchemaDiagnostic(SchemaSeverity.Error, ex.Message, uri.AbsoluteUri, ex.LineNumber, ex.LinePosition)], ex);
        }
        return file;
    }
}

/// <summary>What a catalog lookup for the schema compiler ended with.</summary>
internal enum SelectionKind
{
    /// <summary>The catalog says nothing about the name.</summary>
    None,

    /// <summary>The catalog gives an address, which may have no canonical form.</summary>
    Found,

    /// <summary>The entry that was chosen gives no address, or one that is too long.</summary>
    NotUri,

    /// <summary>The address is past what is allowed.</summary>
    OverLimit,
}

/// <summary>The result of a lookup. <paramref name="Target"/> is set for <see cref="SelectionKind.Found"/> only.</summary>
internal readonly record struct Selection(SelectionKind Kind, Uri? Target = null);
