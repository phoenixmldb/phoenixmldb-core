using AwesomeAssertions;
using PhoenixmlDb.Core.Schema;
using Xunit;

#pragma warning disable CA2007 // xUnit runs tests without a synchronization context

namespace PhoenixmlDb.Core.Tests.Schema;

/// <summary>
/// <see cref="XmlCatalog"/> (OASIS XML Catalogs 1.1), and a schema compiled through one: a name
/// is mapped, and what it is mapped to is read from a source or through the gate.
/// </summary>
public sealed class XmlCatalogTests
{
    private static readonly Uri CatalogUri = new("mem://test/cat/catalog.xml");

    private static string Catalog(string body, string attributes = "")
        => $"<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\" {attributes}>\n{body}\n</catalog>";

    private static XmlCatalog Load(string catalog, params SchemaSource[] more)
        => XmlCatalog.Load([CatalogUri], SchemaAccessGate.SuppliedOnly, [SchemaSource.FromText(catalog, CatalogUri), .. more]);

    [Fact]
    public void An_exact_name_is_mapped_and_a_relative_target_resolves_against_the_catalog()
    {
        var catalog = Load(Catalog("""
            <uri name="http://example.org/a.xsd" uri="local/a.xsd"/>
            <system systemId="http://example.org/b.xsd" uri="file:///abs/b.xsd"/>
            """));
        catalog.ResolveUri("http://example.org/a.xsd").Should().Be(new Uri("mem://test/cat/local/a.xsd"));
        catalog.ResolveUri("http://example.org/b.xsd").Should().Be(new Uri("file:///abs/b.xsd"));
        catalog.ResolveUri("http://example.org/c.xsd").Should().BeNull();
        catalog.ResolveUri("http://example.org/A.xsd").Should().BeNull("names compare exactly");
    }

    [Fact]
    public void An_exact_name_wins_over_a_rewrite_and_the_longest_rewrite_prefix_wins()
    {
        var catalog = Load(Catalog("""
            <rewriteURI uriStartString="http://example.org/" rewritePrefix="file:///short/"/>
            <rewriteURI uriStartString="http://example.org/schemas/" rewritePrefix="file:///long/"/>
            <uri name="http://example.org/schemas/exact.xsd" uri="file:///exact.xsd"/>
            <rewriteSystem systemIdStartString="urn:sys:" rewritePrefix="file:///sys/"/>
            """));
        catalog.ResolveUri("http://example.org/schemas/exact.xsd").Should().Be(new Uri("file:///exact.xsd"));
        catalog.ResolveUri("http://example.org/schemas/x/y.xsd").Should().Be(new Uri("file:///long/x/y.xsd"));
        catalog.ResolveUri("http://example.org/other.xsd").Should().Be(new Uri("file:///short/other.xsd"));
        catalog.ResolveUri("urn:sys:z.xsd").Should().Be(new Uri("file:///sys/z.xsd"));
    }

    [Fact]
    public void A_suffix_is_tried_after_the_rewrites_and_the_longest_wins()
    {
        var catalog = Load(Catalog("""
            <uriSuffix uriSuffix="common.xsd" uri="file:///any-common.xsd"/>
            <uriSuffix uriSuffix="/v2/common.xsd" uri="file:///v2-common.xsd"/>
            <systemSuffix systemIdSuffix="types.xsd" uri="file:///types.xsd"/>
            <rewriteURI uriStartString="http://rewritten.example/" rewritePrefix="file:///r/"/>
            """));
        catalog.ResolveUri("http://x.example/v2/common.xsd").Should().Be(new Uri("file:///v2-common.xsd"));
        catalog.ResolveUri("http://x.example/v1/common.xsd").Should().Be(new Uri("file:///any-common.xsd"));
        catalog.ResolveUri("http://x.example/types.xsd").Should().Be(new Uri("file:///types.xsd"));
        catalog.ResolveUri("http://rewritten.example/common.xsd").Should().Be(new Uri("file:///r/common.xsd"));
    }

    [Fact]
    public void A_public_identifier_compares_with_its_white_space_normalized()
    {
        var catalog = Load(Catalog("""<public publicId="-//Example//DTD  Thing   1.0//EN" uri="thing.dtd"/>"""));
        catalog.ResolvePublic(" -//Example//DTD Thing 1.0//EN\n").Should().Be(new Uri("mem://test/cat/thing.dtd"));
        catalog.ResolvePublic("-//Example//DTD Other//EN").Should().BeNull();
    }

    [Fact]
    public void Xml_base_on_the_catalog_a_group_and_an_entry_moves_the_targets()
    {
        var catalog = Load(Catalog("""
            <uri name="a" uri="a.xsd"/>
            <group xml:base="grouped/">
              <uri name="b" uri="b.xsd"/>
              <uri name="c" uri="c.xsd" xml:base="file:///entry/"/>
            </group>
            <uri name="d" uri="d.xsd"/>
            """, attributes: "xml:base=\"http://base.example/root/\""));
        catalog.ResolveUri("a").Should().Be(new Uri("http://base.example/root/a.xsd"));
        catalog.ResolveUri("b").Should().Be(new Uri("http://base.example/root/grouped/b.xsd"));
        catalog.ResolveUri("c").Should().Be(new Uri("file:///entry/c.xsd"));
        catalog.ResolveUri("d").Should().Be(new Uri("http://base.example/root/d.xsd"), "the group's base ends with the group");
    }

    [Fact]
    public void A_files_own_entries_are_tried_before_the_catalogs_it_names_as_next()
    {
        var second = new Uri("mem://test/cat/second.xml");
        var third = new Uri("mem://test/cat/third.xml");
        var catalog = Load(
            Catalog("""
                <nextCatalog catalog="second.xml"/>
                <nextCatalog catalog="third.xml"/>
                <uri name="both" uri="file:///first"/>
                """),
            SchemaSource.FromText(Catalog("""<uri name="both" uri="file:///second"/><uri name="later" uri="file:///second-later"/>"""), second),
            SchemaSource.FromText(Catalog("""<uri name="later" uri="file:///third-later"/><uri name="only" uri="file:///third-only"/>"""), third));
        catalog.ResolveUri("both").Should().Be(new Uri("file:///first"));
        catalog.ResolveUri("later").Should().Be(new Uri("file:///second-later"));
        catalog.ResolveUri("only").Should().Be(new Uri("file:///third-only"));
        catalog.Documents.Select(d => d.Uri).Should().Equal(CatalogUri, second, third);
    }

    [Fact]
    public void A_catalog_that_names_itself_is_read_once()
    {
        var catalog = Load(Catalog("""<nextCatalog catalog="catalog.xml"/><uri name="a" uri="file:///a"/>"""));
        catalog.Documents.Should().ContainSingle();
        catalog.ResolveUri("a").Should().Be(new Uri("file:///a"));
    }

    /// <summary>Most catalog files carry the OASIS document type declaration. Nothing is fetched for it.</summary>
    [Fact]
    public void A_catalog_with_the_usual_document_type_declaration_loads()
    {
        var catalog = Load("""
            <?xml version="1.0"?>
            <!DOCTYPE catalog PUBLIC "-//OASIS//DTD XML Catalogs V1.1//EN" "http://www.oasis-open.org/committees/entity/release/1.1/catalog.dtd">
            """ + Catalog("""<uri name="a" uri="file:///a"/>"""));
        catalog.ResolveUri("a").Should().Be(new Uri("file:///a"));
    }

    [Fact]
    public void Foreign_elements_are_ignored()
    {
        var catalog = Load(Catalog("""
            <other xmlns="urn:not-a-catalog" name="a" uri="file:///wrong"/>
            <uri name="a" uri="file:///a"/>
            """));
        catalog.ResolveUri("a").Should().Be(new Uri("file:///a"));
    }

    // ── delegation ──

    private static SchemaSource File(string name, string body)
        => SchemaSource.FromText(Catalog(body), new Uri("mem://test/cat/" + name));

    [Fact]
    public void A_delegated_name_is_looked_up_in_the_catalog_the_entry_names()
    {
        var catalog = Load(Catalog("""
            <delegateURI uriStartString="http://d.example/" catalog="delegated.xml"/>
            <delegateSystem systemIdStartString="urn:sys:" catalog="delegated.xml"/>
            <uri name="a" uri="file:///a"/>
            """),
            File("delegated.xml", """
                <uri name="http://d.example/x.xsd" uri="file:///delegated/x.xsd"/>
                <system systemId="urn:sys:y" uri="file:///delegated/y.xsd"/>
                """));
        catalog.ResolveUri("http://d.example/x.xsd").Should().Be(new Uri("file:///delegated/x.xsd"));
        catalog.ResolveUri("urn:sys:y").Should().Be(new Uri("file:///delegated/y.xsd"));
        catalog.ResolveUri("a").Should().Be(new Uri("file:///a"));
        catalog.Documents.Should().HaveCount(2, "a catalog two entries delegate to is read once");
    }

    [Fact]
    public void An_entry_of_the_catalog_itself_wins_over_delegation()
    {
        var catalog = Load(Catalog("""
            <delegateURI uriStartString="http://d.example/" catalog="delegated.xml"/>
            <uri name="http://d.example/x.xsd" uri="file:///own/x.xsd"/>
            """),
            File("delegated.xml", """<uri name="http://d.example/x.xsd" uri="file:///delegated/x.xsd"/>"""));
        catalog.ResolveUri("http://d.example/x.xsd").Should().Be(new Uri("file:///own/x.xsd"));
    }

    [Fact]
    public void Delegation_ends_the_lookup_and_the_next_catalogs_are_not_asked()
    {
        // XML Catalogs §7.2.2 step 6: when delegation finds nothing, nothing is found.
        var catalog = Load(Catalog("""
            <delegateURI uriStartString="http://d.example/" catalog="delegated.xml"/>
            <nextCatalog catalog="next.xml"/>
            """),
            File("delegated.xml", """<uri name="http://d.example/other.xsd" uri="file:///delegated/other.xsd"/>"""),
            File("next.xml", """
                <uri name="http://d.example/x.xsd" uri="file:///next/x.xsd"/>
                <uri name="http://e.example/x.xsd" uri="file:///next/e.xsd"/>
                """));
        catalog.ResolveUri("http://d.example/x.xsd").Should().BeNull();
        catalog.ResolveUri("http://e.example/x.xsd").Should().Be(new Uri("file:///next/e.xsd"), "a name no delegate entry matches goes on");
    }

    [Fact]
    public void Delegates_are_asked_longest_prefix_first()
    {
        var catalog = Load(Catalog("""
            <delegateURI uriStartString="http://d.example/" catalog="short.xml"/>
            <delegateURI uriStartString="http://d.example/deep/" catalog="long.xml"/>
            """),
            File("short.xml", """
                <uri name="http://d.example/deep/x.xsd" uri="file:///short/x.xsd"/>
                <uri name="http://d.example/deep/only-short.xsd" uri="file:///short/only.xsd"/>
                """),
            File("long.xml", """<uri name="http://d.example/deep/x.xsd" uri="file:///long/x.xsd"/>"""));
        catalog.ResolveUri("http://d.example/deep/x.xsd").Should().Be(new Uri("file:///long/x.xsd"));
        catalog.ResolveUri("http://d.example/deep/only-short.xsd").Should().Be(new Uri("file:///short/only.xsd"));
    }

    [Fact]
    public void A_catalog_that_delegates_to_itself_answers_and_does_not_loop()
    {
        var catalog = Load(Catalog("""<delegateURI uriStartString="http://d.example/" catalog="catalog.xml"/>"""));
        catalog.ResolveUri("http://d.example/x.xsd").Should().BeNull();
    }

    [Fact]
    public void A_delegated_catalog_that_cannot_be_read_fails_the_load()
        => FluentActions.Invoking(() => Load(Catalog("""<delegateURI uriStartString="http://d.example/" catalog="missing.xml"/>""")))
            .Should().Throw<SchemaCompilationException>().WithMessage("*'missing.xml' is not available*");

    [Fact]
    public void A_public_identifier_is_delegated_by_its_prefix()
    {
        var catalog = Load(Catalog("""<delegatePublic publicIdStartString="-//Example//" catalog="pub.xml"/>"""),
            File("pub.xml", """<public publicId="-//Example//DTD One//EN" uri="file:///one.dtd"/>"""));
        catalog.ResolvePublic("-//Example//DTD   One//EN").Should().Be(new Uri("file:///one.dtd"));
        catalog.ResolvePublic("-//Other//DTD One//EN").Should().BeNull();
    }

    [Fact]
    public void Two_catalogs_that_differ_only_in_what_they_delegate_to_have_different_identities()
    {
        const string top = """<delegateURI uriStartString="http://d.example/" catalog="delegated.xml"/>""";
        var first = Load(Catalog(top), File("delegated.xml", """<uri name="http://d.example/x" uri="file:///one"/>"""));
        var second = Load(Catalog(top), File("delegated.xml", """<uri name="http://d.example/x" uri="file:///two"/>"""));
        var again = Load(Catalog(top), File("delegated.xml", """<uri name="http://d.example/x" uri="file:///one"/>"""));
        second.Identity.Should().NotBe(first.Identity);
        again.Identity.Should().Be(first.Identity);
    }

    /// <summary>
    /// A delegates to C and then B; C delegates to A and then D. B and D both know the name.
    /// Delegation ends at a fixed depth, and from there B is reached first. A lookup that asked
    /// each catalog only once would give D.
    /// </summary>
    [Fact]
    public void A_cycle_of_catalogs_gives_the_target_that_the_depth_decides()
    {
        var catalog = Load(Catalog("""<delegateURI uriStartString="urn:x:" catalog="a.xml"/>"""),
            File("a.xml", """
                <delegateURI uriStartString="urn:x:" catalog="c.xml"/>
                <delegateURI uriStartString="urn:x:" catalog="b.xml"/>
                """),
            File("b.xml", """<uri name="urn:x:n" uri="file:///b"/>"""),
            File("c.xml", """
                <delegateURI uriStartString="urn:x:" catalog="a.xml"/>
                <delegateURI uriStartString="urn:x:" catalog="d.xml"/>
                """),
            File("d.xml", """<uri name="urn:x:n" uri="file:///d"/>"""));
        catalog.ResolveUri("urn:x:n").Should().Be(new Uri("file:///b"));
        catalog.Select("urn:x:n", null, default).Target.Should().Be(new Uri("file:///b"));
    }

    [Fact]
    public void A_catalog_named_by_several_entries_is_asked_in_the_order_of_the_longest()
    {
        var catalog = Load(Catalog("""
            <delegateURI uriStartString="urn:x" catalog="one.xml"/>
            <delegateURI uriStartString="urn:x:" catalog="two.xml"/>
            <delegateURI uriStartString="urn:x:n" catalog="one.xml"/>
            """),
            File("one.xml", """<uri name="urn:x:n" uri="file:///one"/>"""),
            File("two.xml", """<uri name="urn:x:n" uri="file:///two"/><uri name="urn:x:m" uri="file:///two-m"/>"""));
        catalog.ResolveUri("urn:x:n").Should().Be(new Uri("file:///one"));
        catalog.ResolveUri("urn:x:m").Should().Be(new Uri("file:///two-m"));
    }

    [Fact]
    public void Of_two_entries_that_are_equally_long_the_first_wins()
    {
        var catalog = Load(Catalog("""
            <rewriteURI uriStartString="urn:r:" rewritePrefix="file:///first/"/>
            <rewriteURI uriStartString="urn:r:" rewritePrefix="file:///second/"/>
            <uriSuffix uriSuffix=".end" uri="file:///first-end"/>
            <uriSuffix uriSuffix=".end" uri="file:///second-end"/>
            """));
        catalog.ResolveUri("urn:r:a").Should().Be(new Uri("file:///first/a"));
        catalog.ResolveUri("urn:s:a.end").Should().Be(new Uri("file:///first-end"));
    }

    // ── a rewrite that makes no URI ──

    private const string NoUri = "urn:r://[";

    private const string RewriteToNoUri = """
        <rewriteURI uriStartString="urn:r:" rewritePrefix="mem:"/>
        <uriSuffix uriSuffix="[" uri="file:///suffix"/>
        """;

    [Fact]
    public void After_a_rewrite_that_makes_no_uri_the_public_lookup_skips_the_suffixes_and_goes_on()
    {
        Uri.TryCreate("mem://[", UriKind.Absolute, out _).Should().BeFalse("the test needs a rewrite that makes no URI");
        var later = File("next.xml", $"""<uri name="{NoUri}" uri="file:///later"/>""");

        Load(Catalog(RewriteToNoUri)).ResolveUri(NoUri).Should().BeNull();
        Load(Catalog(RewriteToNoUri + """<nextCatalog catalog="next.xml"/>"""), later)
            .ResolveUri(NoUri).Should().Be(new Uri("file:///later"));
        Load(Catalog(RewriteToNoUri + """<delegateURI uriStartString="urn:r:" catalog="next.xml"/>"""), later)
            .ResolveUri(NoUri).Should().Be(new Uri("file:///later"));
        Load(Catalog(RewriteToNoUri + $"""<system systemId="{NoUri}" uri="file:///system"/>"""))
            .ResolveUri(NoUri).Should().Be(new Uri("file:///system"));
    }

    [Fact]
    public void After_a_rewrite_that_makes_no_uri_the_schema_compiler_tries_nothing_else()
    {
        var later = File("next.xml", $"""<uri name="{NoUri}" uri="file:///later"/>""");
        string[] entries =
        [
            RewriteToNoUri,
            RewriteToNoUri + """<nextCatalog catalog="next.xml"/>""",
            RewriteToNoUri + """<delegateURI uriStartString="urn:r:" catalog="next.xml"/>""",
            RewriteToNoUri + $"""<system systemId="{NoUri}" uri="file:///system"/>""",
        ];
        foreach (var entry in entries)
            Load(Catalog(entry), later).Select(NoUri, null, default).Should().Be(new Selection(SelectionKind.NotUri));
    }

    [Fact]
    public void A_publicid_urn_that_stands_for_another_one_is_looked_up_as_that_one()
    {
        const string nested = "urn:publicid:urn%3Apublicid%3Athing";
        XmlCatalog.UnwrapPublicIdUrn(nested).Should().Be("urn:publicid:thing");
        var catalog = Load(Catalog("""<public publicId="thing" uri="file:///thing"/>"""));
        catalog.ResolveUri(nested).Should().Be(new Uri("file:///thing"));
        catalog.ResolvePublic("urn:publicid:thing").Should().Be(new Uri("file:///thing"));
        catalog.Select(nested, null, default).Target.Should().Be(new Uri("file:///thing"));
    }

    // ── limits and addresses that are refused ──

    [Theory]
    [InlineData(10, 100)]
    [InlineData(100, 10)]
    public async Task At_most_one_byte_more_than_a_limit_is_read_of_a_catalog(long document, long total)
    {
        using var stream = new CountingStream(30);
        var act = async () => await XmlCatalog.LoadAsync([CatalogUri], SchemaAccessGate.SuppliedOnly,
            [SchemaSource.FromStore(CatalogUri, _ => new ValueTask<Stream>(stream), "1")],
            new SchemaCompileOptions { MaxDocumentBytes = document, MaxTotalBytes = total });
        // Of a catalog the two limits have one message.
        await act.Should().ThrowAsync<SchemaCompilationException>()
            .WithMessage("The catalog 'mem://test/cat/catalog.xml' is larger than the limit for what one load may read.");
        stream.Taken.Should().Be(11);
        stream.Closed.Should().BeTrue();
    }

    [Fact]
    public async Task An_exception_where_the_stream_of_a_catalog_is_closed_takes_the_place_of_the_size_error()
    {
        var failure = new IOException("closing");
        using var stream = new CountingStream(30) { Closing = () => throw failure };
        var act = async () => await XmlCatalog.LoadAsync([CatalogUri], SchemaAccessGate.SuppliedOnly,
            [SchemaSource.FromStore(CatalogUri, _ => new ValueTask<Stream>(stream), "1")],
            new SchemaCompileOptions { MaxDocumentBytes = 10 });
        (await act.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(failure);
    }

    /// <summary>Two sources with one absolute URI, of which only the second can be made again. Nothing is opened.</summary>
    [Fact]
    public async Task A_source_is_refused_also_where_a_later_one_replaces_it()
    {
        var root = new Uri("file:///t/catalog.xml");
        Uri.TryCreate(root, "//b.xsd", out var edge).Should().BeTrue();
        if (SchemaUri.Canonical(edge!) is not null)
        {
            OperatingSystem.IsLinux().Should().BeFalse("this address has no canonical form on Linux");
            return;
        }
        var replacement = new Uri(edge!.AbsoluteUri);
        SchemaUri.Canonical(replacement).Should().NotBeNull();

        var act = async () => await XmlCatalog.LoadAsync([root], SchemaAccessGate.SuppliedOnly,
        [
            SchemaSource.FromText(Catalog(""), root),
            SchemaSource.FromText(Catalog(""), edge),
            SchemaSource.FromText(Catalog(""), replacement),
        ]);
        (await act.Should().ThrowAsync<SchemaCompilationException>().WithMessage(SchemaUri.RefusedMessage))
            .Which.Diagnostics.Should().ContainSingle().Which.SourceUri.Should().BeNull();
    }

    [Fact]
    public void What_the_schema_compiler_is_given_takes_from_its_allowance()
    {
        var catalog = Load(Catalog("""
            <uri name="a" uri="file:///a"/>
            <rewriteURI uriStartString="urn:r:" rewritePrefix="file:///r/"/>
            """));
        foreach (var (name, target) in new[] { ("a", new Uri("file:///a")), ("urn:r:b", new Uri("file:///r/b")) })
        {
            var cost = AddressAllowance.PerAddress + AddressAllowance.LengthOf(target);
            catalog.Select(name, new AddressAllowance(cost - 1), default).Kind.Should().Be(SelectionKind.OverLimit);
            catalog.Select(name, new AddressAllowance(cost), default).Should().Be(new Selection(SelectionKind.Found, target));
        }
        catalog.Select("nothing", new AddressAllowance(0), default).Kind.Should().Be(SelectionKind.None);
    }

    /// <summary>Short text only: the test gives the load an allowance that is nearly nothing.</summary>
    [Fact]
    public async Task Every_address_a_load_makes_counts_whether_it_is_kept_or_not()
    {
        var longer = "mem://test/" + new string('a', 100) + "/";
        // A later entry that would be used does not save the load.
        foreach (var entry in new[] { "<uri name=\"a\" uri=\"b\"/>", "<uri name=\"a\" uri=\"http://[\"/>" })
        {
            var text = Catalog(string.Concat(Enumerable.Repeat(entry, 40)) + "<uri name=\"z\" uri=\"z\"/>", $"xml:base=\"{longer}\"");
            SchemaSource[] sources = [SchemaSource.FromText(text, CatalogUri)];

            var act = async () => await XmlCatalog.LoadWithAsync([CatalogUri], SchemaAccessGate.SuppliedOnly, sources,
                null, new AddressAllowance(0), default);

            var diagnostic = (await act.Should().ThrowAsync<SchemaCompilationException>().WithMessage(AddressAllowance.LimitMessage))
                .Which.Diagnostics.Should().ContainSingle().Which;
            diagnostic.SourceUri.Should().BeNull();
            (await XmlCatalog.LoadAsync([CatalogUri], SchemaAccessGate.SuppliedOnly, sources))
                .ResolveUri("z").Should().Be(new Uri(longer + "z"));
        }
    }

    /// <summary>An address that is a file, whose path changes when it is made again. Nothing is opened.</summary>
    [Theory]
    [InlineData("""<nextCatalog catalog="//b.xsd"/>""")]
    [InlineData("""<delegateURI uriStartString="a" catalog="//b.xsd"/>""")]
    public async Task A_link_that_cannot_be_made_again_fails_the_load(string link)
    {
        var root = new Uri("file:///t/catalog.xml");
        Uri.TryCreate(root, "//b.xsd", out var edge).Should().BeTrue();
        if (SchemaUri.Canonical(edge!) is not null)
        {
            OperatingSystem.IsLinux().Should().BeFalse("this address has no canonical form on Linux");
            return;
        }

        var act = async () => await XmlCatalog.LoadAsync([root], SchemaAccessGate.SuppliedOnly,
            [SchemaSource.FromText(Catalog(link), root)]);
        (await act.Should().ThrowAsync<SchemaCompilationException>().WithMessage(SchemaUri.RefusedMessage))
            .Which.Diagnostics.Should().ContainSingle().Which.SourceUri.Should().Be(root.AbsoluteUri);

        // A root and a source that nothing uses are refused too, and the failure names neither.
        SchemaSource[] plain = [SchemaSource.FromText(Catalog(""), root)];
        var asRoot = async () => await XmlCatalog.LoadAsync([edge!], SchemaAccessGate.SuppliedOnly, plain);
        var asSource = async () => await XmlCatalog.LoadAsync([root], SchemaAccessGate.SuppliedOnly,
            [.. plain, SchemaSource.FromText(Catalog(""), edge!)]);
        foreach (var refused in new[] { asRoot, asSource })
            (await refused.Should().ThrowAsync<SchemaCompilationException>().WithMessage(SchemaUri.RefusedMessage))
                .Which.Diagnostics.Should().ContainSingle().Which.SourceUri.Should().BeNull();
    }

    // ── loading ──

    private sealed class CatalogGate(Dictionary<string, string> files) : ISchemaAccessGate
    {
        public List<SchemaDocumentRequest> Asked { get; } = [];
        public string Identity => "catalogs";

        public ValueTask<SchemaDocumentContent?> OpenAsync(SchemaDocumentRequest request, CancellationToken cancellationToken)
        {
            Asked.Add(request);
            return new(files.TryGetValue(request.Uri.AbsoluteUri, out var text)
                ? new SchemaDocumentContent(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)), "1")
                : null);
        }

        public ValueTask<string?> GetVersionAsync(SchemaDocumentRequest request, CancellationToken cancellationToken) => default;
    }

    [Fact]
    public async Task What_a_file_delegates_to_is_read_before_its_next_catalogs_and_each_file_once()
    {
        var gate = new CatalogGate(new()
        {
            ["mem://test/cat/catalog.xml"] = Catalog("""
                <nextCatalog catalog="next.xml"/>
                <delegateURI uriStartString="urn:d:" catalog="delegated.xml"/>
                <delegateURI uriStartString="urn:e:" catalog="./delegated.xml"/>
                """),
            ["mem://test/cat/delegated.xml"] = Catalog("""<nextCatalog catalog="after.xml"/>"""),
            ["mem://test/cat/after.xml"] = Catalog("""
                <delegateURI uriStartString="urn:d:" catalog="catalog.xml"/>
                <uri name="urn:e:n" uri="file:///after"/>
                """),
            ["mem://test/cat/next.xml"] = Catalog("""<delegateURI uriStartString="urn:f:" catalog="delegated.xml"/>"""),
        });

        // The root is asked for in the caller's words, and named in its canonical form after that.
        var catalog = await XmlCatalog.LoadAsync([new Uri("MEM://test/cat/catalog.xml")], gate);

        gate.Asked.Select(r => r.Uri.AbsoluteUri).Should().Equal("mem://test/cat/catalog.xml",
            "mem://test/cat/delegated.xml", "mem://test/cat/after.xml", "mem://test/cat/next.xml");
        catalog.Documents.Select(d => d.Uri.AbsoluteUri).Should().Equal(gate.Asked.Select(r => r.Uri.AbsoluteUri));
        gate.Asked.Select(r => r.Location).Should().Equal("MEM://test/cat/catalog.xml", "delegated.xml", "after.xml", "next.xml");
        gate.Asked[0].Uri.OriginalString.Should().Be("MEM://test/cat/catalog.xml");
        gate.Asked[1].Referrer!.OriginalString.Should().Be("mem://test/cat/catalog.xml");
        catalog.Documents[0].Uri.OriginalString.Should().Be("mem://test/cat/catalog.xml");
        catalog.ResolveUri("urn:e:n").Should().Be(new Uri("file:///after"));
    }

    /// <summary>
    /// The shared file is in the top tree, as a next catalog, and in the tree it is delegated to.
    /// The allowance has no room left to grow, so what is read adds nothing, and exactly what
    /// one parse of each file costs is left in it.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task A_file_in_two_trees_is_parsed_once(int missing)
    {
        const string location = "s.xml";
        const string target = "t";
        var shared = new Uri(CatalogUri, location);
        SchemaSource[] sources =
        [
            SchemaSource.FromText(Catalog($"""
                <delegateURI uriStartString="urn:d:" catalog="{location}"/>
                <nextCatalog catalog="{location}"/>
                """), CatalogUri),
            SchemaSource.FromText(Catalog($"""<uri name="n" uri="{target}"/>"""), shared),
        ];
        // Two links in the first file and one target in the shared one. Each result is no longer
        // than its base and its text together, so it costs no more than they do.
        var cost = (3 * AddressAllowance.PerAddress)
            + (2 * (AddressAllowance.LengthOf(CatalogUri) + location.Length))
            + AddressAllowance.LengthOf(shared) + target.Length;
        var allowance = new AddressAllowance();
        allowance.AddRead(long.MaxValue);
        allowance.TryCharge(long.MaxValue - cost + missing).Should().BeTrue();

        var act = async () => await XmlCatalog.LoadWithAsync([CatalogUri], SchemaAccessGate.SuppliedOnly, sources,
            null, allowance, default);

        if (missing > 0)
        {
            await act.Should().ThrowAsync<SchemaCompilationException>().WithMessage(AddressAllowance.LimitMessage);
            return;
        }
        var catalog = await act();
        catalog.ResolveUri("n").Should().Be(new Uri(shared, target));
        catalog.Documents.Should().HaveCount(2);
        allowance.TryCharge(1).Should().BeFalse("the load took all that was left");
    }

    // ── prefer ──

    [Theory]
    [InlineData("", true)]
    [InlineData("prefer=\"public\"", true)]
    [InlineData("prefer=\"system\"", false)]
    public void Prefer_says_whether_a_public_entry_is_used_when_there_is_a_system_identifier(string attribute, bool used)
    {
        var catalog = Load(Catalog("""<public publicId="-//Example//DTD One//EN" uri="file:///one.dtd"/>""", attribute));
        var found = catalog.ResolveExternalIdentifier("-//Example//DTD One//EN", "http://unknown.example/one.dtd");
        if (used)
            found.Should().Be(new Uri("file:///one.dtd"));
        else
            found.Should().BeNull();
        // With no system identifier the public entry is always used.
        catalog.ResolveExternalIdentifier("-//Example//DTD One//EN", null).Should().Be(new Uri("file:///one.dtd"));
    }

    [Fact]
    public void A_group_sets_prefer_for_its_own_entries()
    {
        var catalog = Load(Catalog("""
            <group prefer="public"><public publicId="-//A//" uri="file:///a.dtd"/></group>
            <public publicId="-//B//" uri="file:///b.dtd"/>
            """, "prefer=\"system\""));
        catalog.ResolveExternalIdentifier("-//A//", "http://x.example/s").Should().Be(new Uri("file:///a.dtd"));
        catalog.ResolveExternalIdentifier("-//B//", "http://x.example/s").Should().BeNull();
    }

    [Fact]
    public void The_system_identifier_is_looked_up_before_the_public_one()
    {
        var catalog = Load(Catalog("""
            <public publicId="-//A//" uri="file:///by-public.dtd"/>
            <system systemId="http://x.example/a.dtd" uri="file:///by-system.dtd"/>
            """));
        catalog.ResolveExternalIdentifier("-//A//", "http://x.example/a.dtd").Should().Be(new Uri("file:///by-system.dtd"));
    }

    // ── normalization ──

    [Fact]
    public void Names_compare_after_the_characters_a_uri_cannot_hold_are_encoded()
    {
        var catalog = Load(Catalog("""
            <uri name="http://example.org/my schema.xsd" uri="file:///spaced.xsd"/>
            <uri name="http://example.org/caf%C3%A9.xsd" uri="file:///cafe.xsd"/>
            """));
        catalog.ResolveUri("http://example.org/my%20schema.xsd").Should().Be(new Uri("file:///spaced.xsd"));
        catalog.ResolveUri("http://example.org/my schema.xsd").Should().Be(new Uri("file:///spaced.xsd"));
        catalog.ResolveUri("http://example.org/caf\u00e9.xsd").Should().Be(new Uri("file:///cafe.xsd"));
    }

    [Theory]
    [InlineData("a b", "a%20b")]
    [InlineData("a%20b", "a%20b")]
    [InlineData("a\\b{c}|d^e`f\"g<h>", "a%5Cb%7Bc%7D%7Cd%5Ee%60f%22g%3Ch%3E")]
    [InlineData("\u00e9", "%C3%A9")]
    [InlineData("\ud83d\ude00", "%F0%9F%98%80")]
    [InlineData("http://example.org/plain.xsd?q=1#f", "http://example.org/plain.xsd?q=1#f")]
    public void Uri_normalization(string written, string normalized)
        => XmlCatalog.NormalizeUri(written).Should().Be(normalized);

    [Theory]
    [InlineData("urn:publicid:-:Example:DTD+One:EN", "-//Example//DTD One//EN")]
    [InlineData("URN:PUBLICID:a;b%3Ac%2Fd%2Be%3Bf%27g%3Fh%23i%25j", "a::b:c/d+e;f'g?h#i%j")]
    public void A_publicid_urn_is_the_public_identifier_it_stands_for(string name, string publicId)
        => XmlCatalog.UnwrapPublicIdUrn(name).Should().Be(publicId);

    [Fact]
    public void A_publicid_urn_is_looked_up_as_a_public_identifier_wherever_it_is_written()
    {
        var catalog = Load(Catalog("""
            <public publicId="-//Example//DTD One//EN" uri="file:///one.dtd"/>
            <system systemId="urn:publicid:-:Example:DTD+Two:EN" uri="file:///two.dtd"/>
            """));
        catalog.ResolveUri("urn:publicid:-:Example:DTD+One:EN").Should().Be(new Uri("file:///one.dtd"));
        catalog.ResolveExternalIdentifier(null, "urn:publicid:-:Example:DTD+One:EN").Should().Be(new Uri("file:///one.dtd"));
        catalog.ResolvePublic("-//Example//DTD Two//EN").Should().Be(new Uri("file:///two.dtd"));
        XmlCatalog.UnwrapPublicIdUrn("http://example.org/x").Should().BeNull();
    }

    [Fact]
    public void A_next_catalog_that_cannot_be_read_fails_the_load()
        => FluentActions.Invoking(() => Load(Catalog("""<nextCatalog catalog="missing.xml"/>""")))
            .Should().Throw<SchemaCompilationException>().WithMessage("*'missing.xml' is not available*");

    [Fact]
    public void A_catalog_that_is_not_well_formed_fails_the_load()
        => FluentActions.Invoking(() => Load("<catalog xmlns='urn:oasis:names:tc:entity:xmlns:xml:catalog'><uri"))
            .Should().Throw<SchemaCompilationException>().WithMessage("*not well-formed*");

    [Fact]
    public void The_identity_follows_the_entries_and_their_order()
    {
        const string one = """<uri name="a" uri="file:///a"/><uri name="b" uri="file:///b"/>""";
        Load(Catalog(one)).Identity.Should().Be(Load(Catalog(one + "<!-- a comment -->")).Identity);
        Load(Catalog(one)).Identity.Should().NotBe(Load(Catalog("""<uri name="b" uri="file:///b"/><uri name="a" uri="file:///a"/>""")).Identity);
        Load(Catalog(one)).Identity.Should().NotBe(XmlCatalog.Empty.Identity);
    }

    // ---- a schema compiled through a catalog ----

    private static readonly Uri RootUri = new("mem://test/schemas/main.xsd");
    private static readonly Uri LocalXml = new("mem://test/local/w3c/xml.xsd");

    private const string XmlNamespaceSchema = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="http://www.w3.org/XML/1998/namespace">
          <xs:include schemaLocation="xml-parts.xsd"/>
        </xs:schema>
        """;

    private const string XmlParts = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="http://www.w3.org/XML/1998/namespace">
          <xs:attribute name="lang" type="xs:language"/>
        </xs:schema>
        """;

    private static string Importing(string import) => $"""
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:c" xmlns="urn:c" elementFormDefault="qualified">
          {import}
          <xs:element name="p"><xs:complexType><xs:attribute ref="xml:lang" use="required"/></xs:complexType></xs:element>
        </xs:schema>
        """;

    private sealed class RefusingGate : ISchemaAccessGate
    {
        public List<Uri> Asked { get; } = [];
        public string Identity => "refusing";
        public ValueTask<SchemaDocumentContent?> OpenAsync(SchemaDocumentRequest request, CancellationToken cancellationToken)
        {
            Asked.Add(request.Uri);
            return default;
        }
        public ValueTask<string?> GetVersionAsync(SchemaDocumentRequest request, CancellationToken cancellationToken) => default;
    }

    private static readonly SchemaSource[] LocalCopies =
    [
        SchemaSource.FromText(XmlNamespaceSchema, LocalXml),
        SchemaSource.FromText(XmlParts, new Uri("mem://test/local/w3c/xml-parts.xsd")),
    ];

    private static readonly XmlCatalog ToLocal = Load(Catalog(
        """<uri name="http://www.w3.org/2001/xml.xsd" uri="mem://test/local/w3c/xml.xsd"/>"""));

    /// <summary>
    /// The schema names a document on the network. The catalog maps it to a local copy, the gate
    /// is never asked for the network address, and the copy's own relative include is found next
    /// to the copy.
    /// </summary>
    [Fact]
    public void A_mapped_location_is_read_from_where_the_catalog_says()
    {
        var gate = new RefusingGate();
        var schema = SchemaCompiler.Compile([RootUri], gate,
            [SchemaSource.FromText(Importing("""<xs:import namespace="http://www.w3.org/XML/1998/namespace" schemaLocation="http://www.w3.org/2001/xml.xsd"/>"""), RootUri), .. LocalCopies],
            new SchemaCompileOptions { Catalog = ToLocal });

        gate.Asked.Should().BeEmpty();
        schema.Documents.Select(d => d.Uri.AbsoluteUri).Should().BeEquivalentTo(
            RootUri.AbsoluteUri, "mem://test/local/w3c/xml.xsd", "mem://test/local/w3c/xml-parts.xsd");
        SchemaValidator.Validate(schema, "<p xmlns='urn:c' xml:lang='en'/>").IsValid.Should().BeTrue();
        SchemaValidator.Validate(schema, "<p xmlns='urn:c' xml:lang='not a language'/>").IsValid.Should().BeFalse();
    }

    [Fact]
    public void Without_the_catalog_the_same_schema_asks_the_gate_for_the_network_address()
    {
        var gate = new RefusingGate();
        var act = () => SchemaCompiler.Compile([RootUri], gate,
            [SchemaSource.FromText(Importing("""<xs:import namespace="http://www.w3.org/XML/1998/namespace" schemaLocation="http://www.w3.org/2001/xml.xsd"/>"""), RootUri), .. LocalCopies]);
        act.Should().Throw<SchemaCompilationException>();
        gate.Asked.Should().Equal(new Uri("http://www.w3.org/2001/xml.xsd"));
    }

    [Fact]
    public void An_import_that_names_only_a_namespace_is_found_through_the_catalog()
    {
        var byNamespace = Load(Catalog("""<uri name="http://www.w3.org/XML/1998/namespace" uri="mem://test/local/w3c/xml.xsd"/>"""));
        var sources = new[] { SchemaSource.FromText(Importing("""<xs:import namespace="http://www.w3.org/XML/1998/namespace"/>"""), RootUri) }.Concat(LocalCopies).ToArray();

        var schema = SchemaCompiler.Compile([RootUri], SchemaAccessGate.SuppliedOnly, sources, new SchemaCompileOptions { Catalog = byNamespace });

        schema.Documents.Should().HaveCount(3);
        SchemaValidator.Validate(schema, "<p xmlns='urn:c' xml:lang='not a language'/>").IsValid.Should().BeFalse();
    }

    [Fact]
    public void A_root_is_mapped_too()
    {
        var published = new Uri("http://schemas.example/main.xsd");
        var catalog = Load(Catalog($"""<uri name="{published}" uri="{RootUri}"/>"""));
        var schema = SchemaCompiler.Compile([published], SchemaAccessGate.SuppliedOnly,
            [SchemaSource.FromText("<xs:schema xmlns:xs='http://www.w3.org/2001/XMLSchema' targetNamespace='urn:r'><xs:element name='r' type='xs:string'/></xs:schema>", RootUri)],
            new SchemaCompileOptions { Catalog = catalog });
        schema.Roots.Should().Equal(published);
        schema.Documents.Should().ContainSingle().Which.Uri.Should().Be(RootUri);
        SchemaValidator.Validate(schema, "<r xmlns='urn:r'/>").IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task The_catalog_is_part_of_what_a_cached_schema_is_found_by()
    {
        var cache = new SchemaCache();
        var sources = new[] { SchemaSource.FromText("<xs:schema xmlns:xs='http://www.w3.org/2001/XMLSchema' targetNamespace='urn:r'/>", RootUri) };
        var none = await cache.GetAsync([RootUri], SchemaAccessGate.SuppliedOnly, sources);
        var same = await cache.GetAsync([RootUri], SchemaAccessGate.SuppliedOnly, sources, new SchemaCompileOptions());
        var with = await cache.GetAsync([RootUri], SchemaAccessGate.SuppliedOnly, sources, new SchemaCompileOptions { Catalog = ToLocal });
        same.Should().BeSameAs(none);
        with.Should().NotBeSameAs(none);
    }
}
