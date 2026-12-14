using System.Net;
using System.Text;
using System.Xml;
using PhoenixmlDb.Core.Xml;
using Xunit;

#pragma warning disable CA2000 // FakeHandler owns the responses it gives, and a response owns its body
#pragma warning disable CA2007 // xUnit runs tests without a synchronization context

namespace PhoenixmlDb.Core.Tests.Xml;

/// <summary>
/// What an <c>xi:include</c> may read, and how much. Files are small and harmless, in a new
/// directory of the test. Remote responses are made by the test: nothing uses a network.
/// </summary>
[Collection(DeadlineTests.Name)]
public sealed class XIncludeAccessTests : IDisposable
{
    private const string XiNs = "http://www.w3.org/2001/XInclude";
    private const string OutsideText = "outside-the-root";
    private static readonly TimeSpan SafeEnd = TimeSpan.FromSeconds(10);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"xi-access-{Guid.NewGuid():N}");
    private readonly string _root;

    public XIncludeAccessTests()
    {
        _root = Path.Combine(_dir, "root");
        Directory.CreateDirectory(_root);
        Write("root/a.xml", "<item>inside</item>");
        Write("root/a.txt", "inside");
        Write("root/sub/b.xml", "<item>below</item>");
        Write("outside.xml", $"<item>{OutsideText}</item>");
        Write("outside.txt", OutsideText);
        Write("root-other/a.xml", $"<item>{OutsideText}</item>");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* best effort */ }
        catch (UnauthorizedAccessException) { /* best effort */ }
    }

    private void Write(string name, string content)
    {
        var path = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private Uri Master => new(Path.Combine(_root, "master.xml"));

    private static LocalFileResourceResolver Reader(params string[] roots) => new() { AllowedRoots = roots };

    private static XIncludeOptions With(IXmlResourceResolver? resolver) => new() { Enabled = true, Resolver = resolver };

    private static XmlDocument Load(string content)
    {
        var doc = new XmlDocument { PreserveWhitespace = true };
        doc.LoadXml($"<m xmlns:xi=\"{XiNs}\">{content}</m>");
        return doc;
    }

    private static string Include(string href, string parse = "xml", string inner = "") =>
        $"<xi:include href=\"{href}\" parse=\"{parse}\">{inner}</xi:include>";

    private const string Fallback = "<xi:fallback><f>fallback</f></xi:fallback>";

    private string Expand(string content, XIncludeOptions options) =>
        XIncludeProcessor.Expand(Load(content), Master, options).DocumentElement!.InnerText;

    /// <summary>The refusal is fatal, whatever the fallback, and says nothing about where a file is.</summary>
    private XIncludeException Refused(string content, XIncludeOptions options)
    {
        var ex = Assert.Throws<XIncludeException>(() => Expand(content, options));
        Assert.True(ex.IsFatal);
        Assert.Equal(XIncludeErrorKind.ResourceError, ex.Kind);
        Assert.Null(ex.InnerException);
        Assert.DoesNotContain(_dir, ex.ToString().Split(Environment.NewLine)[0], StringComparison.Ordinal);
        Assert.DoesNotContain(OutsideText, ex.Message, StringComparison.Ordinal);
        return ex;
    }

    private sealed class CountingResolver : IXmlResourceResolver
    {
        public int Calls { get; private set; }
        public Func<Uri, string>? Xml { get; init; }

        public XmlReader ResolveXml(Uri absolute)
        {
            Calls++;
            return XmlReader.Create(new StringReader(Xml?.Invoke(absolute) ?? throw new InvalidOperationException("custom")));
        }

        public string ResolveText(Uri absolute, string? encoding, string? accept, string? acceptLanguage)
        {
            Calls++;
            return "text";
        }
    }

    // ── off, and on with nothing approved ──

    [Fact]
    public void Off_is_an_error_and_the_document_is_not_changed()
    {
        var resolver = new CountingResolver();
        // Malformed when XInclude is on: no href, and a misplaced fallback.
        var doc = Load("<xi:include/><xi:fallback/>" + Include("a.xml"));
        var before = doc.OuterXml;

        var ex = Assert.Throws<InvalidOperationException>(
            () => XIncludeProcessor.Expand(doc, Master, new XIncludeOptions { Resolver = resolver }));

        Assert.Equal("XIncludeOptions.Enabled is false. Set it to true before calling Expand.", ex.Message);
        Assert.Equal(before, doc.OuterXml);
        Assert.Equal(0, resolver.Calls);
    }

    // ── what is checked first ──

    private static string TextInclude(string href, string encoding, string inner = "") =>
        $"<xi:include href=\"{href}\" parse=\"text\" encoding=\"{encoding}\">{inner}</xi:include>";

    [Theory]
    [InlineData("../outside.txt", true)]
    [InlineData("a.txt", false)]
    public void A_file_that_may_not_be_read_is_refused_before_its_encoding_is_checked(string href, bool approveRoot) =>
        Refused(TextInclude(href, "no-such-encoding", Fallback),
            With(approveRoot ? Reader(_root) : Reader()));

    [Fact]
    public void An_unknown_encoding_of_an_approved_file_uses_the_fallback_or_fails_without_a_path()
    {
        var options = With(Reader(_root));
        Assert.Equal("fallback", Expand(TextInclude("a.txt", "no-such-encoding", Fallback), options));

        var ex = Assert.Throws<XIncludeException>(() => Expand(TextInclude("a.txt", "no-such-encoding"), options));
        Assert.True(ex.IsFatal);
        Assert.Equal(XIncludeErrorKind.ResourceError, ex.Kind);
        Assert.Null(ex.InnerException);
        Assert.Contains("no-such-encoding", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(_dir, ex.ToString().Split(Environment.NewLine)[0], StringComparison.Ordinal);
    }

    [Fact]
    public void A_remote_text_that_may_not_be_fetched_is_refused_before_its_encoding_is_checked()
    {
        using var handler = new FakeHandler(_ => Body("text"));
        using var client = new HttpClient(handler);
        Refused(TextInclude("http://h.example/t", "no-such-encoding", Fallback),
            With(new LocalFileResourceResolver { AllowRemote = false, RemoteClient = client }));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void An_unknown_encoding_of_an_allowed_remote_text_sends_no_request()
    {
        using var handler = new FakeHandler(_ => Body("text"));
        using var client = new HttpClient(handler);
        var options = With(new LocalFileResourceResolver { AllowRemote = true, RemoteClient = client });

        Assert.Equal("fallback", Expand(TextInclude("http://h.example/t", "no-such-encoding", Fallback), options));

        var ex = Assert.Throws<XIncludeException>(() => Expand(TextInclude("http://h.example/t", "no-such-encoding"), options));
        Assert.True(ex.IsFatal);
        Assert.Contains("http://h.example/t", ex.Message, StringComparison.Ordinal);
        Assert.IsAssignableFrom<ArgumentException>(ex.InnerException?.InnerException);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void A_same_document_pointer_that_selects_nothing_fails_without_a_path()
    {
        var ex = Assert.Throws<XIncludeException>(() => Expand("<xi:include xpointer=\"nothing\"/>", With(Reader())));
        Assert.True(ex.IsFatal);
        Assert.Equal(XIncludeErrorKind.ResourceError, ex.Kind);
        Assert.Null(ex.InnerException);
        Assert.Contains("'nothing'", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(_dir, ex.ToString().Split(Environment.NewLine)[0], StringComparison.Ordinal);
        Assert.Equal("fallback", Expand("<xi:include xpointer=\"nothing\">" + Fallback + "</xi:include>", With(Reader())));
    }

    // XInclude 1.1, section 3.1: only U+0020 to U+007E. The values are character references, so
    // that the XML parser keeps them as they are.
    [Theory]
    [InlineData("xml", "accept", "text/&#233;")]
    [InlineData("text", "accept", "&#127;")]
    [InlineData("xml", "accept-language", "en&#9;")]
    [InlineData("text", "accept-language", "&#160;")]
    public void A_character_that_is_not_allowed_in_accept_or_accept_language_is_fatal(
        string parse, string name, string value)
    {
        var resolver = new CountingResolver { Xml = _ => "<r/>" };
        var ex = Assert.Throws<XIncludeException>(() => Expand(
            $"<xi:include href=\"a.xml\" parse=\"{parse}\" {name}=\"{value}\">{Fallback}</xi:include>", With(resolver)));
        Assert.True(ex.IsFatal);
        Assert.Equal(XIncludeErrorKind.MalformedInclude, ex.Kind);
        Assert.Equal($"xi:include has a character that is not allowed in its {name} attribute.", ex.Message);
        Assert.Equal(0, resolver.Calls);
    }

    [Theory]
    [InlineData("xml", "x")]
    [InlineData("text", "text")]
    public void All_characters_from_space_to_tilde_are_allowed(string parse, string expected)
    {
        var resolver = new CountingResolver { Xml = _ => "<r>x</r>" };
        var all = new StringBuilder();
        for (var c = ' '; c <= '~'; c++) all.Append(c);
        var value = System.Security.SecurityElement.Escape(all.ToString());

        var result = Expand(
            $"<xi:include href=\"a.xml\" parse=\"{parse}\" accept=\"{value}\" accept-language=\"{value}\"/>", With(resolver));

        Assert.Equal(expected, result);
        Assert.Equal(1, resolver.Calls);
    }

    [Theory]
    [InlineData("parse=\"other\" accept=\"&#233;\" accept-language=\"&#233;\"", "parse='other'")]
    [InlineData("accept=\"&#233;\" accept-language=\"&#233;\"", "its accept attribute")]
    public void Parse_is_checked_first_then_accept_then_accept_language(string attributes, string expected)
    {
        var ex = Assert.Throws<XIncludeException>(
            () => Expand($"<xi:include href=\"a.xml\" {attributes}/>", With(new CountingResolver())));
        Assert.Equal(XIncludeErrorKind.MalformedInclude, ex.Kind);
        Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a.xml", "xml", false)]
    [InlineData("a.txt", "text", false)]
    [InlineData("a.xml", "xml", true)]
    [InlineData("a.txt", "text", true)]
    [InlineData("missing.xml", "xml", false)]
    public void No_file_is_read_by_default_also_with_AllowRemote(string href, string parse, bool allowRemote) =>
        Refused(Include(href, parse, Fallback), new XIncludeOptions { Enabled = true, AllowRemote = allowRemote });

    [Fact]
    public void A_reader_with_no_roots_reads_no_file()
    {
        var reader = new LocalFileResourceResolver();
        Assert.True(Assert.Throws<XIncludeException>(() => reader.ResolveXml(new Uri(Path.Combine(_root, "a.xml")))).IsFatal);
        Assert.True(Assert.Throws<XIncludeException>(
            () => reader.ResolveText(new Uri(Path.Combine(_root, "a.txt")), null, null, null)).IsFatal);
    }

    [Fact]
    public void Same_document_includes_need_no_file() =>
        Assert.Equal("xx", Expand("<a xml:id='k'>x</a><xi:include xpointer='k'/>", With(null)));

    // ── approved folders ──

    [Fact]
    public void Files_below_a_root_are_read()
    {
        var absolute = new Uri(Path.Combine(_root, "a.xml")).AbsoluteUri;
        Assert.Equal("insideinsidebelowinside",
            Expand(Include("a.xml") + Include("a.txt", "text") + Include("sub/b.xml") + Include(absolute), With(Reader(_root))));
    }

    [Theory]
    [InlineData("../outside.xml", "xml")]
    [InlineData("../outside.txt", "text")]
    [InlineData("%2e%2e/outside.xml", "xml")]
    [InlineData("sub/../../outside.xml", "xml")]
    [InlineData("../root-other/a.xml", "xml")]
    [InlineData("../missing.xml", "xml")]
    public void A_path_outside_the_roots_is_refused(string href, string parse) =>
        Refused(Include(href, parse, Fallback), With(Reader(_root)));

    // ── an encoded separator ──
    // What "%2F" in a reference means depends on how its base URI was made. With a base made from
    // a path ("path") it stays in the file name, and the file is below the root. With a base that
    // is written as "file://" ("file") it is a separator, and the file is outside the root, so it
    // is refused. "%5C" is "\": with a "path" base it stays in the file name, as "%2F" does. With
    // a "file" base it is a separator on Windows, so the file is refused, and on Linux it is a
    // character of a name below the root. Each row has the one result that its base must give on
    // Linux and the one on Windows. What fails is named by a fixed text: a failure must not show a
    // path or anything from a file. These tests check the result. They do not count how often a
    // file is opened or read.

    private const string RefusedFile =
        "XInclude access to a local file is not allowed. A file must be in an approved folder "
        + "(LocalFileResourceResolver.AllowedRoots), on a system where that can be checked.";

    private const string UnreadFile = "XInclude could not read a local file. The xi:include has no xi:fallback.";

    private static string Encoded(string parse, string separator) =>
        ".." + separator + (parse == "xml" ? "outside.xml" : "outside.txt");

    private static string OnThisSystem(string linux, string windows) => OperatingSystem.IsWindows() ? windows : linux;

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.Ordinal);

    private static bool Has(string text, string part) => text.Contains(part, StringComparison.Ordinal);

    private Uri Base(string form)
    {
        var path = Path.Combine(_root, "master.xml");
        // On Windows the path has a drive ("C:") and "\" separators, and "~" can be in a short name.
        // A "file:" URI writes the drive after three slashes, with "/" separators.
        var windows = OperatingSystem.IsWindows();
        var plain = path.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'
                || (windows ? c is '\\' or ':' or '~' : c == '/'))
            && (!windows || (path.Length > 3 && path[1] == ':' && path[2] == '\\' && path.IndexOf(':', 2) < 0));
        Assert.True(plain, "the path has a character that a URI can escape");
        var written = form != "file" ? path : windows ? "file:///" + path.Replace('\\', '/') : "file://" + path;
        var master = new Uri(written);
        var made = Same(master.OriginalString, written);
        Assert.True(made, "the base was not made from the intended text");
        return master;
    }

    /// <summary>Expands, and checks first that nothing from outside the root is in what it gives.</summary>
    private (XmlDocument? Result, Exception? Error) ExpandFrom(string form, string content)
    {
        var master = Base(form);
        var results = new List<XmlDocument>();
        var error = Record.Exception(() => results.Add(XIncludeProcessor.Expand(Load(content), master, With(Reader(_root)))));
        var outside = results.Exists(r => Has(r.OuterXml, OutsideText)) || Has(error?.Message ?? "", OutsideText);
        Assert.False(outside, "possible outside content");
        return (results.FirstOrDefault(), error);
    }

    private XmlDocument Succeeds(string form, string content)
    {
        var (result, error) = ExpandFrom(form, content);
        var succeeded = result is not null;
        Assert.True(succeeded, $"expected a result, got {error?.GetType().Name ?? "nothing"}");
        return result!;
    }

    /// <summary>The whole message is compared, so it has no path and nothing from a file.</summary>
    private void Fails(string form, string content, string message)
    {
        var (_, error) = ExpandFrom(form, content);
        var exact = error is XIncludeException { IsFatal: true, Kind: XIncludeErrorKind.ResourceError, InnerException: null }
            && error.GetType() == typeof(XIncludeException)
            && Same(error.Message, message);
        Assert.True(exact, $"expected the exact error, got {error?.GetType().Name ?? "a result"}");
    }

    private void Gives(string expected, string form, string content)
    {
        switch (expected)
        {
            case "refused":
                Fails(form, content, RefusedFile);
                break;

            case "unread":
                Fails(form, content, UnreadFile);
                break;

            case "fallback":
                var result = Succeeds(form, content);
                var fallback = result.GetElementsByTagName("f").Count == 1
                    && result.GetElementsByTagName("include", XiNs).Count == 0
                    && Same(result.DocumentElement!.InnerText, "fallback")
                    && !Has(result.OuterXml, "outside.");
                Assert.True(fallback, "the result is not exactly the fallback");
                break;

            case "inside":
                var inside = Same(Succeeds(form, content).DocumentElement!.InnerText, "inside-encoded");
                Assert.True(inside, "the result is not exactly the file in the root");
                break;

            default:
                Assert.Fail("not a result that a row can have");
                break;
        }
    }

    [Theory]
    [InlineData("xml", "%2F", "path", "fallback", "fallback")]
    [InlineData("text", "%2F", "path", "fallback", "fallback")]
    [InlineData("xml", "%2F", "file", "refused", "refused")]
    [InlineData("text", "%2F", "file", "refused", "refused")]
    [InlineData("xml", "%5C", "path", "fallback", "fallback")]
    [InlineData("text", "%5C", "path", "fallback", "fallback")]
    [InlineData("xml", "%5C", "file", "fallback", "refused")]
    [InlineData("text", "%5C", "file", "fallback", "refused")]
    public void An_encoded_separator_gives_the_fallback_or_a_refusal(
        string parse, string separator, string form, string linux, string windows)
    {
        var expected = OnThisSystem(linux, windows);
        var direct = Include(Encoded(parse, separator), parse, Fallback);
        Gives(expected, form, direct);
        if (expected == "fallback")
        {
            var path = Has(Succeeds(form, direct).OuterXml, _dir);
            Assert.False(path, "the result has the path of the folder");
        }
    }

    [Theory]
    [InlineData("xml", "%2F", "path", "unread", "unread")]
    [InlineData("text", "%2F", "path", "unread", "unread")]
    [InlineData("xml", "%2F", "file", "refused", "refused")]
    [InlineData("text", "%2F", "file", "refused", "refused")]
    [InlineData("xml", "%5C", "path", "unread", "unread")]
    [InlineData("text", "%5C", "path", "unread", "unread")]
    [InlineData("xml", "%5C", "file", "unread", "refused")]
    [InlineData("text", "%5C", "file", "unread", "refused")]
    public void An_encoded_separator_without_a_fallback_gives_an_error_with_no_path(
        string parse, string separator, string form, string linux, string windows) =>
        Gives(OnThisSystem(linux, windows), form, Include(Encoded(parse, separator), parse));

    /// <summary>
    /// The file in the root has the encoded text in its name. With a "file" base on Linux, "%5C"
    /// names another file ("\" in its name), which is not there, so the fallback is used.
    /// </summary>
    [Theory]
    [InlineData("xml", "%2F", "path", "inside", "inside")]
    [InlineData("text", "%2F", "path", "inside", "inside")]
    [InlineData("xml", "%2F", "file", "refused", "refused")]
    [InlineData("text", "%2F", "file", "refused", "refused")]
    [InlineData("xml", "%5C", "path", "inside", "inside")]
    [InlineData("text", "%5C", "path", "inside", "inside")]
    [InlineData("xml", "%5C", "file", "fallback", "refused")]
    [InlineData("text", "%5C", "file", "fallback", "refused")]
    public void A_file_with_an_encoded_separator_in_its_name_is_read_or_refused(
        string parse, string separator, string form, string linux, string windows)
    {
        Write("root/" + Encoded(parse, separator), parse == "xml" ? "<item>inside-encoded</item>" : "inside-encoded");
        Gives(OnThisSystem(linux, windows), form, Include(Encoded(parse, separator), parse, Fallback));
    }

    /// <summary>The base of the second include is the URI that the first one was resolved to.</summary>
    [Theory]
    [InlineData("xml", "%2F", "path", "fallback", "fallback")]
    [InlineData("text", "%2F", "path", "fallback", "fallback")]
    [InlineData("xml", "%2F", "file", "refused", "refused")]
    [InlineData("text", "%2F", "file", "refused", "refused")]
    [InlineData("xml", "%5C", "path", "fallback", "fallback")]
    [InlineData("text", "%5C", "path", "fallback", "fallback")]
    [InlineData("xml", "%5C", "file", "fallback", "refused")]
    [InlineData("text", "%5C", "file", "fallback", "refused")]
    public void An_encoded_separator_in_an_included_document_gives_the_fallback_or_a_refusal(
        string parse, string separator, string form, string linux, string windows)
    {
        Write("root/nested.xml", $"<n xmlns:xi=\"{XiNs}\">{Include(Encoded(parse, separator), parse, Fallback)}</n>");
        Gives(OnThisSystem(linux, windows), form, Include("nested.xml"));
    }

    [Fact]
    public void Neither_an_absolute_uri_nor_xml_base_reaches_outside_the_roots()
    {
        var outside = new Uri(Path.Combine(_dir, "outside.xml")).AbsoluteUri;
        Refused(Include(outside, inner: Fallback), With(Reader(_root)));
        Refused($"<a xml:base=\"{new Uri(_dir + "/").AbsoluteUri}\">{Include("outside.xml", inner: Fallback)}</a>", With(Reader(_root)));
    }

    [Fact]
    public void A_missing_file_below_a_root_uses_the_fallback_or_fails_without_a_path()
    {
        Assert.Equal("fallback", Expand(Include("missing.xml", inner: Fallback), With(Reader(_root))));
        Refused(Include("missing.xml"), With(Reader(_root)));
        Refused(Include("missing.txt", "text"), With(Reader(_root)));
    }

    [Theory]
    [InlineData("xml")]
    [InlineData("text")]
    public void A_link_out_of_the_root_is_refused(string parse)
    {
        File.CreateSymbolicLink(Path.Combine(_root, "link"), Path.Combine(_dir, "outside.xml"));
        Directory.CreateSymbolicLink(Path.Combine(_root, "linked"), _dir);

        Refused(Include("link", parse, Fallback), With(Reader(_root)));
        Refused(Include("linked/outside.xml", parse, Fallback), With(Reader(_root)));
    }

    [Fact]
    public void A_link_inside_the_root_and_a_root_that_is_a_link_are_allowed()
    {
        File.CreateSymbolicLink(Path.Combine(_root, "link"), Path.Combine(_root, "a.xml"));
        var linkedRoot = Path.Combine(_dir, "linked-root");
        Directory.CreateSymbolicLink(linkedRoot, "root");

        Assert.Equal("inside", Expand(Include("link"), With(Reader(_root))));
        Assert.Equal("inside", Expand(Include(new Uri(Path.Combine(linkedRoot, "a.xml")).AbsoluteUri), With(Reader(linkedRoot))));
    }

    /// <summary>
    /// On Linux, the <c>..</c> in a link's target is applied where the link before it leads, as Linux
    /// does, and the file is read. On Windows, a root reached through a link whose target has a
    /// <c>..</c> is not used, and every file is refused. (A root reached through a link with no
    /// <c>..</c> is used on both: <see cref="A_link_inside_the_root_and_a_root_that_is_a_link_are_allowed"/>.)
    /// </summary>
    [Fact]
    public void A_root_is_resolved_as_the_operating_system_resolves_it()
    {
        Write("other/place/root/a.xml", "<item>real</item>");
        Directory.CreateDirectory(Path.Combine(_dir, "other", "deep"));
        Directory.CreateSymbolicLink(Path.Combine(_dir, "jump"), Path.Combine("other", "deep"));
        Directory.CreateSymbolicLink(Path.Combine(_dir, "chosen"), Path.Combine("jump", "..", "place", "root"));
        var chosen = Path.Combine(_dir, "chosen");

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal("real", Expand(Include(new Uri(Path.Combine(chosen, "a.xml")).AbsoluteUri), With(Reader(chosen))));
            return;
        }

        // Windows opens place\root for "chosen". Neither that file nor the one in the directory that
        // the Linux rule gives is read; the second one is read if the root is used.
        Write("place/root/a.xml", "<item>real</item>");
        foreach (var file in new[] { Path.Combine(chosen, "a.xml"), Path.Combine(_dir, "other", "place", "root", "a.xml") })
        {
            var ex = Refused(Include(new Uri(file).AbsoluteUri, inner: Fallback), With(Reader(chosen)));
            Assert.Equal(RefusedFile, ex.Message);
        }
    }

    [Fact]
    public void A_root_that_cannot_be_used_approves_nothing_and_the_others_still_work()
    {
        var bad = new[] { "", "relative", "/", "/proc", Path.Combine(_dir, "missing"), Path.Combine(_root, "a.xml"), null! };
        Refused(Include("a.xml", inner: Fallback), With(Reader(bad)));
        Assert.Equal("inside", Expand(Include("a.xml"), With(Reader([.. bad, _root]))));
        Assert.Empty(new LocalFileResourceResolver { AllowedRoots = null! }.AllowedRoots);
    }

    [Fact]
    public void A_change_to_the_list_of_roots_after_it_is_set_has_no_effect()
    {
        var roots = new List<string>();
        var reader = new LocalFileResourceResolver { AllowedRoots = roots };
        roots.Add(_root);

        Assert.Empty(reader.AllowedRoots);
        Refused(Include("a.xml", inner: Fallback), With(reader));
    }

    /// <summary>A file whose path cannot be had is refused, and only the real path of a root counts.</summary>
    [Theory]
    [InlineData("real", true, true)]
    [InlineData("real", false, false)]
    [InlineData("configured", true, false)]
    [InlineData(null, true, false)]
    public void The_open_file_decides(string? under, bool canSeek, bool approved)
    {
        var opened = under is null ? null : Path.DirectorySeparatorChar + under + Path.DirectorySeparatorChar + "a";
        var root = new ApprovedFile.Root(Path.DirectorySeparatorChar + "configured", Path.DirectorySeparatorChar + "real");
        Assert.Equal(approved, ApprovedFile.IsApproved(opened, canSeek, [root]));
    }

    [Theory]
    [InlineData("/r/a", "/r", '/', true)]
    [InlineData("/r", "/r", '/', false)]
    [InlineData("/r/", "/r", '/', false)]
    [InlineData("/root-other/a", "/root", '/', false)]
    [InlineData("/r\\a", "/r", '/', false)]
    [InlineData("/R/a", "/r", '/', false)]
    [InlineData("C:\\r\\a", "C:\\r", '\\', true)]
    public void Under_a_root_means_after_its_separator(string path, string root, char separator, bool under) =>
        Assert.Equal(under, ApprovedFile.IsUnder(path, root, separator));

    [Theory]
    [InlineData("/a/b", false, "/a/b")]
    [InlineData("a/b", false, null)]
    [InlineData("", false, null)]
    [InlineData(null, false, null)]
    [InlineData("/proc", false, null)]
    [InlineData("/proc/self/x", false, null)]
    [InlineData("/process/x", false, "/process/x")]
    [InlineData("c:\\a\\B.xml", true, "C:\\a\\B.xml")]
    [InlineData("c:a", true, null)]
    [InlineData("\\a", true, null)]
    [InlineData("\\\\server\\share\\a", true, null)]
    [InlineData("\\\\?\\C:\\a", true, null)]
    [InlineData("\\\\.\\pipe\\a", true, null)]
    [InlineData("C:\\a:stream", true, null)]
    [InlineData("C:\\a.\\b", true, null)]
    [InlineData("C:\\a \\b", true, null)]
    [InlineData("C:\\x\\nul", true, null)]
    [InlineData("C:\\x\\Com1.txt", true, null)]
    [InlineData("C:\\x\\LPT\u00B2", true, null)]
    [InlineData("C:\\x\\com10", true, "C:\\x\\com10")]
    public void Only_one_form_of_path_is_compared(string? path, bool windows, string? expected) =>
        Assert.Equal(expected, ApprovedFile.Comparable(path, windows));

    [Theory]
    [InlineData("file://server/share/a.xml")]
    [InlineData("file://localhost/a.xml")]
    [InlineData("file:///a.xml?q")]
    [InlineData("file:///a.xml#f")]
    public void Other_forms_of_file_uri_are_refused_also_with_AllowRemote(string written)
    {
        var reader = new LocalFileResourceResolver { AllowRemote = true, AllowedRoots = [_root] };
        Assert.True(Assert.Throws<XIncludeException>(() => reader.ResolveXml(new Uri(written))).IsFatal);
    }

    // ── limits ──

    [Theory]
    [InlineData(2, true)]
    [InlineData(3, false)]
    [InlineData(0, false)]
    public void Every_request_counts_for_every_resolver(int max, bool exceeded)
    {
        // XML that fails, text in its fallback, and text: three requests. The last include asks for nothing.
        var resolver = new CountingResolver();
        var options = new XIncludeOptions { Enabled = true, Resolver = resolver, MaxResourceRequests = max };
        var content = Include("x.xml", inner: $"<xi:fallback>{Include("y.txt", "text")}</xi:fallback>")
            + Include("z.txt", "text", "<xi:fallback>hidden</xi:fallback>") + "<a xml:id='k'/><xi:include xpointer='k'/>";

        if (exceeded)
        {
            var ex = Assert.Throws<XIncludeException>(() => Expand(content, options));
            Assert.Equal((XIncludeErrorKind.LimitExceeded, true), (ex.Kind, ex.IsFatal));
            Assert.Equal(max, resolver.Calls);
        }
        else
        {
            Assert.Equal("texttext", Expand(content, options));
            Assert.Equal(3, resolver.Calls);
        }
    }

    [Fact]
    public void Requests_in_included_content_count_too()
    {
        var resolver = new CountingResolver { Xml = uri => $"<a xmlns:xi='{XiNs}'>{Include(uri.AbsolutePath + "x")}</a>" };
        var ex = Assert.Throws<XIncludeException>(() => Expand(Include("x"),
            new XIncludeOptions { Enabled = true, Resolver = resolver, MaxResourceRequests = 5 }));
        Assert.Equal(XIncludeErrorKind.LimitExceeded, ex.Kind);
        Assert.Equal(5, resolver.Calls);
    }

    [Theory]
    [InlineData("a.xml", "xml")]
    [InlineData("a.txt", "text")]
    public void The_bytes_of_all_resources_are_limited_and_the_fallback_is_not_used(string href, string parse)
    {
        var size = new FileInfo(Path.Combine(_root, href)).Length;
        var twice = Include(href, parse, Fallback) + Include(href, parse, Fallback);

        Assert.Equal("insideinside", Expand(twice, new XIncludeOptions
        {
            Enabled = true, Resolver = Reader(_root), MaxTotalResourceBytes = 2 * size,
        }));
        var ex = Assert.Throws<XIncludeException>(() => Expand(twice, new XIncludeOptions
        {
            // Also more than one resource may have: the total still decides.
            Enabled = true, Resolver = Reader(_root), MaxTotalResourceBytes = size - 1, MaxResourceBytes = size - 1,
        }));
        Assert.Equal((XIncludeErrorKind.LimitExceeded, true), (ex.Kind, ex.IsFatal));
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(0, -1, false)]
    [InlineData(-1, 0, false)]
    [InlineData(1, -1, false)]
    public void The_lower_limit_for_one_resource_that_is_set_applies(int options, int reader, bool read)
    {
        // 0 is "not set" here; other numbers are the size of the file and that much more or less.
        var size = (int)new FileInfo(Path.Combine(_root, "a.txt")).Length;
        static int Limit(int size, int value) => value == 0 ? 0 : size + value;

        Assert.Equal(read ? "inside" : "fallback", Expand(Include("a.txt", "text", Fallback), new XIncludeOptions
        {
            Enabled = true,
            MaxResourceBytes = Limit(size, options),
            Resolver = new LocalFileResourceResolver { AllowedRoots = [_root], MaxResourceBytes = Limit(size, reader) },
        }));
    }

    [Theory]
    [InlineData(10, 10, 100)]
    [InlineData(9, 10, 100)]
    [InlineData(0, 0, 0)]
    public async Task A_limited_read_gets_everything_up_to_the_limit(int length, long max, long total)
    {
        var source = new MemoryStream(new byte[length]);
        var limiter = new XIncludeLimiter(new XIncludeOptions { MaxTotalResourceBytes = total });
        var bytes = await LocalFileResourceResolver.ReadLimitedAsync(b => new ValueTask<int>(source.Read(b.Span)), max, limiter);
        Assert.Equal(length, bytes.Length);
    }

    [Theory]
    [InlineData(10, 100, XIncludeErrorKind.ResourceError)]
    [InlineData(100, 10, XIncludeErrorKind.LimitExceeded)]
    [InlineData(10, 10, XIncludeErrorKind.LimitExceeded)]
    public async Task A_limited_read_takes_at_most_one_byte_too_many(long max, long total, XIncludeErrorKind kind)
    {
        var source = new MemoryStream(new byte[1000]);
        var limiter = new XIncludeLimiter(new XIncludeOptions { MaxTotalResourceBytes = total });
        var ex = await Assert.ThrowsAsync<XIncludeException>(async () =>
            await LocalFileResourceResolver.ReadLimitedAsync(b => new ValueTask<int>(source.Read(b.Span)), max, limiter));
        Assert.Equal(kind, ex.Kind);
        Assert.Equal(11, source.Position);
    }

    // ── remote, with responses made here ──

    /// <summary>
    /// Keeps each response it gives and disposes it at the end of the test. The reader disposes
    /// it earlier, but a failure before that must not leave it open.
    /// </summary>
    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        private readonly List<HttpResponseMessage> _responses = [];
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var response = respond(request);
            _responses.Add(response);
            return response;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _responses.ForEach(r => r.Dispose());
            }

            base.Dispose(disposing);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Send(request, cancellationToken));
    }

    /// <summary>
    /// A body with no known length, which can stop sending until it is cancelled. If it is not
    /// cancelled it ends by itself after 5 seconds, and says so, so that nothing waits forever.
    /// </summary>
    private sealed class FakeBody(byte[] content, bool stalls) : Stream
    {
        private int _position;
        public int Sent => _position;
        public bool EndedByItself { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = Math.Min(count, content.Length - _position);
            Array.Copy(content, _position, buffer, offset, n);
            _position += n;
            return n;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (stalls && _position == content.Length)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
                EndedByItself = true;
                return 0;
            }

            var n = Math.Min(buffer.Length, content.Length - _position);
            content.AsMemory(_position, n).CopyTo(buffer);
            _position += n;
            return n;
        }
    }

    private static HttpResponseMessage Body(string text) =>
        new(HttpStatusCode.OK) { Content = new StreamContent(new FakeBody(Encoding.UTF8.GetBytes(text), stalls: false)) };

    [Fact]
    public void Http_and_https_are_read_with_AllowRemote()
    {
        using var handler = new FakeHandler(r => Body(r.RequestUri!.AbsolutePath == "/t" ? "text" : "<r>xml</r>"));
        using var client = new HttpClient(handler);
        var options = With(new LocalFileResourceResolver { AllowRemote = true, RemoteClient = client });

        Assert.Equal("xmltext", Expand(Include("http://h.example/x")
            + "<xi:include href='https://h.example/t' parse='text' accept='text/plain' accept-language='en'/>", options));

        Assert.Equal("text/plain", handler.Requests[1].Headers.Accept.ToString());
        Assert.Equal("en", handler.Requests[1].Headers.AcceptLanguage.ToString());
    }

    [Theory]
    [InlineData("http://h.example/x", "xml", false)]
    [InlineData("https://h.example/x", "text", false)]
    [InlineData("ftp://h.example/x", "xml", true)]
    [InlineData("ftp://h.example/x", "text", true)]
    [InlineData("data:text/plain,x", "text", true)]
    public void Another_scheme_or_remote_without_AllowRemote_is_refused(string href, string parse, bool allowRemote)
    {
        using var handler = new FakeHandler(_ => Body("<r/>"));
        using var client = new HttpClient(handler);
        Refused(Include(href, parse, Fallback), With(new LocalFileResourceResolver
        {
            AllowRemote = allowRemote, AllowedRoots = [_root], RemoteClient = client,
        }));
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("xml")]
    [InlineData("text")]
    public void A_redirect_response_is_an_error_and_is_not_followed(string parse)
    {
        using var handler = new FakeHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri("http://other.example/");
            return response;
        });
        using var client = new HttpClient(handler);

        Assert.Equal("fallback", Expand(Include("http://h.example/x", parse, Fallback),
            With(new LocalFileResourceResolver { AllowRemote = true, RemoteClient = client })));
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("xml")]
    [InlineData("text")]
    public void A_remote_body_is_not_read_past_the_limit(string parse)
    {
        using var body = new FakeBody(Encoding.UTF8.GetBytes($"<r>{new string('x', 1000)}</r>"), stalls: false);
        using var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });
        using var client = new HttpClient(handler);

        Assert.Equal("fallback", Expand(Include("http://h.example/x", parse, Fallback), With(new LocalFileResourceResolver
        {
            AllowRemote = true, RemoteClient = client, MaxResourceBytes = 100,
        })));
        Assert.Equal(101, body.Sent);
    }

    [Theory]
    [InlineData("xml")]
    [InlineData("text")]
    public async Task A_remote_body_that_stops_ends_at_the_deadline(string parse)
    {
        using var body = new FakeBody("<r>"u8.ToArray(), stalls: true);
        using var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });
        using var client = new HttpClient(handler);
        var options = With(new LocalFileResourceResolver
        {
            AllowRemote = true, RemoteClient = client, RemoteTimeout = TimeSpan.FromMilliseconds(50),
        });

        Assert.Equal("fallback",
            await Task.Run(() => Expand(Include("http://h.example/x", parse, Fallback), options)).WaitAsync(SafeEnd));
        Assert.False(body.EndedByItself);
        Assert.Equal(3, body.Sent);
    }

    [Fact]
    public void By_default_redirects_and_cookies_are_off_and_there_is_a_deadline()
    {
        using var handler = LocalFileResourceResolver.NewRemoteHandler();
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);

        var reader = new LocalFileResourceResolver();
        Assert.False(reader.AllowRemote);
        Assert.Equal(TimeSpan.FromSeconds(30), reader.RemoteTimeout);
        Assert.Equal(TimeSpan.FromSeconds(30), reader.RemoteClient.Timeout);
        Assert.Same(reader.RemoteClient, new LocalFileResourceResolver().RemoteClient);
    }

    // ── errors that keep what they had ──

    [Fact]
    public void A_custom_resolver_error_keeps_its_message_and_inner_exception()
    {
        var ex = Assert.Throws<XIncludeException>(() => Expand(Include("x.xml"), With(new CountingResolver())));
        Assert.Contains("custom", ex.Message, StringComparison.Ordinal);
        Assert.IsType<InvalidOperationException>(ex.InnerException);
    }

    [Fact]
    public void A_file_that_is_not_well_formed_keeps_its_parse_error()
    {
        Write("root/bad.xml", "<a>");
        var ex = Assert.Throws<XIncludeException>(() => Expand(Include("bad.xml"), With(Reader(_root))));
        Assert.IsType<XmlException>(ex.InnerException);
    }

    [Fact]
    public void Included_content_has_the_uri_it_was_asked_for_by_and_not_where_a_link_leads()
    {
        File.CreateSymbolicLink(Path.Combine(_root, "link"), Path.Combine(_root, "sub", "b.xml"));
        var result = XIncludeProcessor.Expand(Load(Include("link")), Master, With(Reader(_root)));
        var item = (XmlElement)result.SelectSingleNode("//item")!;
        Assert.Equal(new Uri(Path.Combine(_root, "link")).AbsoluteUri,
            item.GetAttribute("base", "http://www.w3.org/XML/1998/namespace"));
    }
}
