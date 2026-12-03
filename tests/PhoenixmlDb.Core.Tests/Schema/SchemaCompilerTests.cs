using System.Xml;
using System.Xml.Schema;
using AwesomeAssertions;
using PhoenixmlDb.Core.Schema;
using Xunit;

#pragma warning disable CA2007 // xUnit runs tests without a synchronization context
#pragma warning disable CA2000 // streams handed to the compiler, which disposes them

namespace PhoenixmlDb.Core.Tests.Schema;

/// <summary>
/// <see cref="SchemaCompiler"/>: a schema is the whole of what its roots refer to, and every
/// document of it is read from a supplied <see cref="SchemaSource"/> or through the gate.
/// </summary>
public sealed class SchemaCompilerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "phx-sc-" + Guid.NewGuid().ToString("N"));

    public SchemaCompilerTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static readonly Uri MainUri = new("urn:test:schemas/main.xsd");
    private static readonly Uri PartUri = new("mem://test/schemas/part.xsd");
    private static readonly Uri RootUri = new("mem://test/schemas/main.xsd");

    private const string Part = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:m" xmlns="urn:m">
          <xs:simpleType name="size"><xs:restriction base="xs:integer"><xs:maxInclusive value="9"/></xs:restriction></xs:simpleType>
        </xs:schema>
        """;

    private const string Main = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:m" xmlns="urn:m" elementFormDefault="qualified">
          <xs:include schemaLocation="part.xsd"/>
          <xs:element name="n" type="size"/>
        </xs:schema>
        """;

    private const string Alone = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:a">
          <xs:element name="a" type="xs:string"/>
        </xs:schema>
        """;

    /// <summary>A gate that admits what it is told to and records every request.</summary>
    private sealed class RecordingGate(Dictionary<string, string> admitted) : ISchemaAccessGate
    {
        public List<SchemaDocumentRequest> Requests { get; } = [];
        public string Identity => "recording";

        public ValueTask<SchemaDocumentContent?> OpenAsync(SchemaDocumentRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            return new(admitted.TryGetValue(request.Uri.AbsoluteUri, out var text)
                ? new SchemaDocumentContent(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)), "v:" + text.Length)
                : null);
        }

        public ValueTask<string?> GetVersionAsync(SchemaDocumentRequest request, CancellationToken cancellationToken)
            => new(admitted.TryGetValue(request.Uri.AbsoluteUri, out var text) ? "v:" + text.Length : null);
    }

    private static bool IsValid(CompiledSchema schema, string instance)
    {
        var valid = true;
        var settings = new XmlReaderSettings { ValidationType = ValidationType.Schema, Schemas = schema.SchemaSet };
        settings.ValidationEventHandler += (_, _) => valid = false;
        using var reader = XmlReader.Create(new StringReader(instance), settings);
        while (reader.Read()) { }
        return valid;
    }

    [Fact]
    public void A_schema_made_of_supplied_sources_compiles_without_asking_the_gate()
    {
        var gate = new RecordingGate([]);
        var schema = SchemaCompiler.Compile([RootUri], gate,
            [SchemaSource.FromText(Main, RootUri), SchemaSource.FromText(Part, PartUri)]);

        gate.Requests.Should().BeEmpty();
        IsValid(schema, "<n xmlns='urn:m'>8</n>").Should().BeTrue();
        IsValid(schema, "<n xmlns='urn:m'>12</n>").Should().BeFalse();
        schema.Roots.Should().Equal(RootUri);
        schema.Documents.Select(d => d.Uri).Should().BeEquivalentTo([RootUri, PartUri]);
        schema.Documents.Should().OnlyContain(d => d.Version.StartsWith("sha256:"));
        schema.GateIdentity.Should().Be("recording");
    }

    [Fact]
    public void An_included_document_is_read_through_the_gate_and_recorded()
    {
        var gate = new RecordingGate(new() { [PartUri.AbsoluteUri] = Part });
        var schema = SchemaCompiler.Compile([RootUri], gate, [SchemaSource.FromText(Main, RootUri)]);

        gate.Requests.Should().Equal(new SchemaDocumentRequest(PartUri, "part.xsd", RootUri));
        gate.Requests[0].IsRoot.Should().BeFalse();
        IsValid(schema, "<n xmlns='urn:m'>12</n>").Should().BeFalse();
        schema.Documents.Should().Contain(new SchemaDocumentVersion(PartUri, "v:" + Part.Length));
    }

    [Fact]
    public void A_root_that_no_source_supplies_is_asked_of_the_gate_as_a_root()
    {
        var gate = new RecordingGate(new() { [RootUri.AbsoluteUri] = Main, [PartUri.AbsoluteUri] = Part });
        SchemaCompiler.Compile([RootUri], gate);
        gate.Requests.Should().Equal(
            new SchemaDocumentRequest(RootUri, RootUri.OriginalString, null),
            new SchemaDocumentRequest(PartUri, "part.xsd", RootUri));
        gate.Requests[0].IsRoot.Should().BeTrue();
    }

    /// <summary>
    /// System.Xml reports an include it cannot read as a warning and compiles what is left. Here
    /// the element's type is in the refused document, so that would fail anyway; the next test is
    /// the case where it would not.
    /// </summary>
    [Fact]
    public void A_refused_include_fails_the_compilation()
    {
        var act = () => SchemaCompiler.Compile([RootUri], SchemaAccessGate.SuppliedOnly, [SchemaSource.FromText(Main, RootUri)]);
        act.Should().Throw<SchemaCompilationException>()
            .Which.Diagnostics.Should().Contain(d => d.Severity == SchemaSeverity.Error
                && d.SourceUri == RootUri.AbsoluteUri && d.Message.Contains("'part.xsd' is not available"));
    }

    [Fact]
    public void A_refused_import_fails_the_compilation_even_when_nothing_uses_it()
    {
        const string importer = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:i">
              <xs:import namespace="urn:a" schemaLocation="alone.xsd"/>
              <xs:element name="i" type="xs:string"/>
            </xs:schema>
            """;
        var act = () => SchemaCompiler.Compile([RootUri], SchemaAccessGate.SuppliedOnly, [SchemaSource.FromText(importer, RootUri)]);
        act.Should().Throw<SchemaCompilationException>()
            .Which.Diagnostics.Should().ContainSingle()
            .Which.Message.Should().Contain("'alone.xsd' is not available").And.NotContain("mem://");
    }

    [Fact]
    public void A_refused_root_fails_the_compilation()
    {
        var act = () => SchemaCompiler.Compile([RootUri], SchemaAccessGate.SuppliedOnly);
        act.Should().Throw<SchemaCompilationException>().WithMessage("*not available*");
    }

    [Fact]
    public void A_schema_that_does_not_compile_reports_where()
    {
        const string broken = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:b" xmlns="urn:b">
              <xs:element name="b" type="nosuch"/>
            </xs:schema>
            """;
        var act = () => SchemaCompiler.Compile([RootUri], SchemaAccessGate.SuppliedOnly, [SchemaSource.FromText(broken, RootUri)]);
        var error = act.Should().Throw<SchemaCompilationException>().Which.Diagnostics.Should().ContainSingle().Which;
        error.Severity.Should().Be(SchemaSeverity.Error);
        error.SourceUri.Should().Be(RootUri.AbsoluteUri);
        error.Line.Should().Be(2);
        error.Message.Should().Contain("nosuch");
    }

    [Fact]
    public void A_document_that_is_not_well_formed_is_reported_not_thrown_raw()
    {
        var act = () => SchemaCompiler.Compile([RootUri], SchemaAccessGate.SuppliedOnly, [SchemaSource.FromText("<xs:schema", RootUri)]);
        act.Should().Throw<SchemaCompilationException>().Which.Diagnostics.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_document_type_declaration_is_refused_in_a_root_and_in_an_include(bool inRoot)
    {
        const string doctype = "<!DOCTYPE xs:schema [<!ENTITY e 'x'>]>\n";
        var act = () => SchemaCompiler.Compile([RootUri], SchemaAccessGate.SuppliedOnly,
            [SchemaSource.FromText((inRoot ? doctype : "") + Main, RootUri), SchemaSource.FromText((inRoot ? "" : doctype) + Part, PartUri)]);
        act.Should().Throw<SchemaCompilationException>()
            .Which.Diagnostics.Should().Contain(d => d.Message.Contains("document type declaration")
                && d.SourceUri == (inRoot ? RootUri : PartUri).AbsoluteUri);
    }

    [Theory]
    [InlineData(SchemaCompiler.MaxNestingDepth - 4, true)]
    [InlineData(SchemaCompiler.MaxNestingDepth + 50, false)]
    public void A_document_nested_too_deeply_is_refused_before_it_is_parsed(int depth, bool accepted)
    {
        // Anything is allowed inside xs:appinfo, so depth costs nothing to write.
        var deep = "<xs:schema xmlns:xs='http://www.w3.org/2001/XMLSchema' targetNamespace='urn:d'><xs:annotation><xs:appinfo>"
            + string.Concat(Enumerable.Repeat("<d>", depth)) + string.Concat(Enumerable.Repeat("</d>", depth))
            + "</xs:appinfo></xs:annotation></xs:schema>";
        var act = () => SchemaCompiler.Compile([RootUri], SchemaAccessGate.SuppliedOnly, [SchemaSource.FromText(deep, RootUri)]);
        if (accepted)
            act.Should().NotThrow();
        else
            act.Should().Throw<SchemaCompilationException>().WithMessage("*levels deep*");
    }

    [Fact]
    public void Several_roots_compile_into_one_schema()
    {
        var aloneUri = new Uri("mem://test/other/alone.xsd");
        var schema = SchemaCompiler.Compile([RootUri, aloneUri], SchemaAccessGate.SuppliedOnly,
            [SchemaSource.FromText(Main, RootUri), SchemaSource.FromText(Part, PartUri), SchemaSource.FromText(Alone, aloneUri)]);
        IsValid(schema, "<n xmlns='urn:m'>8</n>").Should().BeTrue();
        IsValid(schema, "<a xmlns='urn:a'>x</a>").Should().BeTrue();
        schema.Documents.Should().HaveCount(3);
    }

    [Fact]
    public void A_compiled_schema_reports_itself_compiled()
        => SchemaCompiler.Compile([MainUri], SchemaAccessGate.SuppliedOnly, [SchemaSource.FromText(Alone, MainUri)])
            .SchemaSet.Should().Match<XmlSchemaSet>(s => s.IsCompiled);

    [Fact]
    public void A_source_needs_an_absolute_uri()
    {
        FluentActions.Invoking(() => SchemaSource.FromText(Alone, new Uri("relative.xsd", UriKind.Relative)))
            .Should().Throw<ArgumentException>().WithMessage("*absolute*");
        FluentActions.Invoking(() => SchemaCompiler.Compile([new Uri("relative.xsd", UriKind.Relative)], SchemaAccessGate.SuppliedOnly))
            .Should().Throw<ArgumentException>().WithMessage("*absolute*");
    }

    [Fact]
    public void Two_sources_with_one_name_are_an_error()
        => FluentActions.Invoking(() => SchemaCompiler.Compile([RootUri], SchemaAccessGate.SuppliedOnly,
                [SchemaSource.FromText(Main, RootUri), SchemaSource.FromText(Alone, RootUri)]))
            .Should().Throw<ArgumentException>().WithMessage("*Two schema sources*");

    [Fact]
    public void A_source_version_follows_its_content()
    {
        SchemaSource.FromText(Alone, RootUri).Version.Should().Be(SchemaSource.FromText(Alone, PartUri).Version);
        SchemaSource.FromText(Alone, RootUri).Version.Should().NotBe(SchemaSource.FromText(Main, RootUri).Version);
        SchemaSource.FromStore(RootUri, _ => new ValueTask<Stream>(new MemoryStream()), "7").Version.Should().Be("7");
    }

    private string Write(string relativePath, string text)
    {
        var path = Path.Combine(_dir, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void The_local_files_gate_reads_a_schema_and_its_include_under_a_root()
    {
        var main = Write("in/main.xsd", Main);
        Write("in/part.xsd", Part);
        var schema = SchemaCompiler.Compile([new Uri(main)], SchemaAccessGate.LocalFiles(Path.Combine(_dir, "in")));
        IsValid(schema, "<n xmlns='urn:m'>12</n>").Should().BeFalse();
        schema.Documents.Should().HaveCount(2).And.OnlyContain(d => d.Version.StartsWith("file:"));
    }

    [Fact]
    public void The_local_files_gate_refuses_an_include_outside_its_roots()
    {
        var main = Write("in/main.xsd", Main.Replace("part.xsd", "../out/part.xsd", StringComparison.Ordinal));
        Write("out/part.xsd", Part);
        var act = () => SchemaCompiler.Compile([new Uri(main)], SchemaAccessGate.LocalFiles(Path.Combine(_dir, "in")));
        act.Should().Throw<SchemaCompilationException>().WithMessage("*not available*");
        // The same schema compiles once the other directory is a root too: it was the gate.
        FluentActions.Invoking(() => SchemaCompiler.Compile([new Uri(main)],
            SchemaAccessGate.LocalFiles(Path.Combine(_dir, "in"), Path.Combine(_dir, "out")))).Should().NotThrow();
    }

    [Fact]
    public void The_local_files_gate_refuses_a_directory_whose_name_only_starts_like_a_root()
    {
        var main = Write("in-other/main.xsd", Alone);
        var act = () => SchemaCompiler.Compile([new Uri(main)], SchemaAccessGate.LocalFiles(Path.Combine(_dir, "in")));
        act.Should().Throw<SchemaCompilationException>();
    }

    [Fact]
    public async Task The_local_files_gate_refuses_what_is_not_a_file()
        => (await SchemaAccessGate.LocalFiles(_dir).OpenAsync(new SchemaDocumentRequest(new Uri("http://example.invalid/a.xsd"), "a.xsd", null), default))
            .Should().BeNull();

    [Fact]
    public async Task A_file_version_changes_when_the_file_does()
    {
        var path = Write("in/alone.xsd", Alone);
        var gate = SchemaAccessGate.LocalFiles(_dir);
        var request = new SchemaDocumentRequest(new Uri(path), path, null);
        async Task<string> VersionAsync()
        {
            var content = (await gate.OpenAsync(request, default))!;
            await content.Content.DisposeAsync();
            // The token without the content is the token with it.
            (await gate.GetVersionAsync(request, default)).Should().Be(content.Version);
            return content.Version;
        }
        var before = await VersionAsync();
        (await VersionAsync()).Should().Be(before);
        await File.WriteAllTextAsync(path, Alone + "<!-- changed -->");
        (await VersionAsync()).Should().NotBe(before);
    }

    [Fact]
    public void Gates_with_the_same_roots_have_the_same_identity()
    {
        var a = Path.Combine(_dir, "a");
        var b = Path.Combine(_dir, "b");
        SchemaAccessGate.LocalFiles(a, b).Identity.Should().Be(SchemaAccessGate.LocalFiles(b, a + Path.DirectorySeparatorChar).Identity);
        SchemaAccessGate.LocalFiles(a).Identity.Should().NotBe(SchemaAccessGate.LocalFiles(b).Identity);
    }

    /// <summary>
    /// Two documents include the same third one, and one of them names it two ways. It is opened
    /// once: a gate may count what it opens against a budget.
    /// </summary>
    [Fact]
    public void Each_document_is_opened_once_for_one_compilation()
    {
        var other = new Uri("mem://test/schemas/other.xsd");
        const string otherText = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:m" xmlns="urn:m">
              <xs:include schemaLocation="part.xsd"/>
              <xs:element name="o" type="size"/>
            </xs:schema>
            """;
        var main = Main.Replace("""<xs:include schemaLocation="part.xsd"/>""",
            """<xs:include schemaLocation="part.xsd"/><xs:include schemaLocation="other.xsd"/><xs:include schemaLocation="./part.xsd"/>""",
            StringComparison.Ordinal);
        var gate = new RecordingGate(new() { [RootUri.AbsoluteUri] = main, [PartUri.AbsoluteUri] = Part, [other.AbsoluteUri] = otherText });

        var schema = SchemaCompiler.Compile([RootUri, RootUri], gate);

        gate.Requests.Select(r => r.Uri).Should().BeEquivalentTo([RootUri, PartUri, other]);
        schema.Documents.Should().HaveCount(3);
        IsValid(schema, "<o xmlns='urn:m'>12</o>").Should().BeFalse();
    }

    [Fact]
    public void A_redefined_document_is_part_of_the_closure()
    {
        const string redefining = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:m" xmlns="urn:m" elementFormDefault="qualified">
              <xs:redefine schemaLocation="part.xsd">
                <xs:simpleType name="size"><xs:restriction base="size"><xs:maxInclusive value="5"/></xs:restriction></xs:simpleType>
              </xs:redefine>
              <xs:element name="n" type="size"/>
            </xs:schema>
            """;
        var gate = new RecordingGate(new() { [PartUri.AbsoluteUri] = Part });
        var schema = SchemaCompiler.Compile([RootUri], gate, [SchemaSource.FromText(redefining, RootUri)]);
        gate.Requests.Should().ContainSingle().Which.Uri.Should().Be(PartUri);
        IsValid(schema, "<n xmlns='urn:m'>5</n>").Should().BeTrue();
        IsValid(schema, "<n xmlns='urn:m'>8</n>").Should().BeFalse();
    }

    private sealed class ThrowingGate(Exception error) : ISchemaAccessGate
    {
        public string Identity => "throwing";
        public ValueTask<SchemaDocumentContent?> OpenAsync(SchemaDocumentRequest request, CancellationToken cancellationToken) => throw error;
        public ValueTask<string?> GetVersionAsync(SchemaDocumentRequest request, CancellationToken cancellationToken) => throw error;
    }

    [Fact]
    public async Task What_a_gate_throws_reaches_the_caller_unchanged()
    {
        var thrown = new InvalidOperationException("the host's own refusal");
        var act = async () => await SchemaCompiler.CompileAsync([RootUri], new ThrowingGate(thrown), [SchemaSource.FromText(Main, RootUri)]);
        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(thrown);
        FluentActions.Invoking(() => SchemaCompiler.Compile([RootUri], new ThrowingGate(thrown)))
            .Should().Throw<InvalidOperationException>().Which.Should().BeSameAs(thrown);
    }

    [Fact]
    public async Task What_a_source_throws_reaches_the_caller_unchanged()
    {
        var thrown = new IOException("the store is away");
        var act = async () => await SchemaCompiler.CompileAsync([RootUri], SchemaAccessGate.SuppliedOnly,
            [SchemaSource.FromStore(RootUri, _ => throw thrown, "1")]);
        (await act.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(thrown);
    }

    [Fact]
    public async Task A_cancelled_token_stops_the_compilation_and_is_given_to_the_source()
    {
        using var cts = new CancellationTokenSource();
        CancellationToken seen = default;
        var source = SchemaSource.FromStore(RootUri, async token =>
        {
            seen = token;
            await cts.CancelAsync();
            return new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Main));
        }, "1");
        var gate = new RecordingGate(new() { [PartUri.AbsoluteUri] = Part });

        var act = async () => await SchemaCompiler.CompileAsync([RootUri], gate, [source], cancellationToken: cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        seen.Should().Be(cts.Token);
        // Cancelled while the root was being read: the include was never asked for.
        gate.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData(10, 100, "*larger than the limit of 10 bytes*")]
    [InlineData(100, 10, "*come to more than the limit of 10 bytes*")]
    public async Task At_most_one_byte_more_than_a_limit_is_read_and_nothing_after_it(long document, long total, string message)
    {
        using var stream = new CountingStream(30);
        var options = new SchemaCompileOptions { MaxDocumentBytes = document, MaxTotalBytes = total };
        var gate = new RecordingGate(new() { [PartUri.AbsoluteUri] = "" });
        var act = async () => await SchemaCompiler.CompileAsync([RootUri, PartUri], gate,
            [SchemaSource.FromStore(RootUri, _ => new ValueTask<Stream>(stream), "1")], options);
        (await act.Should().ThrowAsync<SchemaCompilationException>().WithMessage(message))
            .Which.Diagnostics.Should().ContainSingle();
        stream.Taken.Should().Be(11);
        gate.Requests.Should().BeEmpty("nothing is opened after a document that is too large");
    }

    [Fact]
    public void The_total_limit_counts_every_document()
    {
        var sources = new[] { SchemaSource.FromText(Main, RootUri), SchemaSource.FromText(Part, PartUri) };
        var size = System.Text.Encoding.UTF8.GetByteCount(Main) + System.Text.Encoding.UTF8.GetByteCount(Part);
        FluentActions.Invoking(() => SchemaCompiler.Compile([RootUri], SchemaAccessGate.SuppliedOnly, sources,
            new SchemaCompileOptions { MaxTotalBytes = size })).Should().NotThrow();
        FluentActions.Invoking(() => SchemaCompiler.Compile([RootUri], SchemaAccessGate.SuppliedOnly, sources,
            new SchemaCompileOptions { MaxTotalBytes = size - 1 }))
            .Should().Throw<SchemaCompilationException>().WithMessage("*come to more than the limit*");
    }

    [Fact]
    public void The_document_count_is_limited()
    {
        var sources = new[] { SchemaSource.FromText(Main, RootUri), SchemaSource.FromText(Part, PartUri) };
        FluentActions.Invoking(() => SchemaCompiler.Compile([RootUri], SchemaAccessGate.SuppliedOnly, sources,
            new SchemaCompileOptions { MaxDocuments = 1 })).Should().Throw<SchemaCompilationException>().WithMessage("*more than 1 documents*");
        FluentActions.Invoking(() => SchemaCompiler.Compile([RootUri], SchemaAccessGate.SuppliedOnly, sources,
            new SchemaCompileOptions { MaxDocuments = 2 })).Should().NotThrow();
    }

    [Fact]
    public void The_local_files_gate_refuses_a_link_that_leads_out_of_its_root()
    {
        var outside = Write("out/part.xsd", Part);
        var main = Write("in/main.xsd", Main);
        try
        {
            File.CreateSymbolicLink(Path.Combine(_dir, "in", "part.xsd"), outside);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return; // this account may not create links (Windows without the privilege)
        }
        var inside = SchemaAccessGate.LocalFiles(Path.Combine(_dir, "in"));
        FluentActions.Invoking(() => SchemaCompiler.Compile([new Uri(main)], inside))
            .Should().Throw<SchemaCompilationException>().WithMessage("*'part.xsd' is not available*");
        // The same link is admitted when where it leads is a root as well: the decision is made
        // on the file that was opened.
        FluentActions.Invoking(() => SchemaCompiler.Compile([new Uri(main)],
            SchemaAccessGate.LocalFiles(Path.Combine(_dir, "in"), Path.Combine(_dir, "out")))).Should().NotThrow();
    }

    // ── documents that are not well-formed ──

    private static string Including(params string[] locations)
        => "<xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\" targetNamespace=\"urn:m\">\n"
            + string.Concat(locations.Select(l => $"<xs:include schemaLocation=\"{l}\"/>")) + "</xs:schema>";

    /// <summary>Nothing uses the document, so only the document itself can make this fail.</summary>
    [Fact]
    public void A_document_that_is_referred_to_and_is_not_well_formed_fails_the_compilation()
    {
        // It refers to another document before it ends, which is not read.
        const string unfinished = "<xs:schema xmlns:xs='http://www.w3.org/2001/XMLSchema' targetNamespace='urn:m'>\n<xs:include schemaLocation='more.xsd'/>";
        var gate = new RecordingGate(new() { [RootUri.AbsoluteUri] = Including("part.xsd", "./part.xsd"), [PartUri.AbsoluteUri] = unfinished });

        var act = () => SchemaCompiler.Compile([RootUri], gate);

        var error = act.Should().Throw<SchemaCompilationException>().Which.Diagnostics.Should().ContainSingle().Which;
        error.Severity.Should().Be(SchemaSeverity.Error);
        error.SourceUri.Should().Be(PartUri.AbsoluteUri);
        error.Line.Should().Be(2);
        error.Column.Should().BeGreaterThan(0);
        gate.Requests.Select(r => r.Uri).Should().Equal(RootUri, PartUri);
        // What reads the documents without compiling them has the same rule.
        FluentActions.Invoking(() => SchemaCompiler.Read([RootUri], gate)).Should().Throw<SchemaCompilationException>()
            .Which.Diagnostics.Should().ContainSingle().Which.SourceUri.Should().Be(PartUri.AbsoluteUri);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_root_that_is_not_well_formed_is_one_error_whether_or_not_it_is_referred_to(bool referredTo)
    {
        Uri[] roots = referredTo ? [RootUri, PartUri] : [PartUri];
        var act = () => SchemaCompiler.Compile(roots, SchemaAccessGate.SuppliedOnly,
            [SchemaSource.FromText(Including("part.xsd"), RootUri), SchemaSource.FromText("<xs:schema", PartUri)]);
        act.Should().Throw<SchemaCompilationException>()
            .Which.Diagnostics.Should().ContainSingle().Which.SourceUri.Should().Be(PartUri.AbsoluteUri);
    }

    // ── catalogs, addresses and limits ──

    private static readonly Uri CatalogUri = new("mem://test/catalog.xml");

    private static SchemaCompileOptions WithCatalog(string entries) => new()
    {
        Catalog = XmlCatalog.Load([CatalogUri], SchemaAccessGate.SuppliedOnly, [SchemaSource.FromText(
            $"<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\">{entries}</catalog>", CatalogUri)]),
    };

    [Fact]
    public void An_imported_namespace_whose_document_is_not_well_formed_fails_the_compilation()
    {
        const string importer = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:i"><xs:import namespace="urn:a"/></xs:schema>
            """;
        var act = () => SchemaCompiler.Compile([RootUri], SchemaAccessGate.SuppliedOnly,
            [SchemaSource.FromText(importer, RootUri), SchemaSource.FromText("<xs:schema", PartUri)],
            WithCatalog($"<uri name=\"urn:a\" uri=\"{PartUri.AbsoluteUri}\"/>"));
        act.Should().Throw<SchemaCompilationException>()
            .Which.Diagnostics.Should().ContainSingle().Which.SourceUri.Should().Be(PartUri.AbsoluteUri);
    }

    [Fact]
    public void Where_the_catalog_chooses_what_is_not_a_uri_nothing_else_is_tried()
    {
        const string location = "urn:r://[";
        Uri.TryCreate("mem://[", UriKind.Absolute, out _).Should().BeFalse("the test needs a rewrite that makes no URI");
        var gate = new RecordingGate(new() { [RootUri.AbsoluteUri] = Including(location), [PartUri.AbsoluteUri] = Part });
        var options = WithCatalog("<rewriteURI uriStartString=\"urn:r:\" rewritePrefix=\"mem:\"/>"
            + $"<system systemId=\"{location}\" uri=\"{PartUri.AbsoluteUri}\"/>");
        options.Catalog!.ResolveUri(location).Should().Be(PartUri);

        var act = () => SchemaCompiler.Compile([RootUri], gate, options: options);

        var error = act.Should().Throw<SchemaCompilationException>().Which.Diagnostics.Should().ContainSingle().Which;
        error.Message.Should().Be("The XML catalog gives an address that is not a URI.");
        error.SourceUri.Should().Be(RootUri.AbsoluteUri);
        gate.Requests.Should().ContainSingle();
    }

    /// <summary>An address that is a file, whose path changes when it is made again. Nothing is opened.</summary>
    [Fact]
    public void An_address_that_cannot_be_made_again_is_refused_and_not_named()
    {
        var root = new Uri("file:///t/main.xsd");
        Uri.TryCreate(root, "//b.xsd", out var edge).Should().BeTrue();
        if (SchemaUri.Canonical(edge!) is not null)
        {
            OperatingSystem.IsLinux().Should().BeFalse("this address has no canonical form on Linux");
            return;
        }

        var child = () => SchemaCompiler.Compile([root], SchemaAccessGate.SuppliedOnly, [SchemaSource.FromText(Including("//b.xsd"), root)]);
        var error = child.Should().Throw<SchemaCompilationException>().Which.Diagnostics.Should().ContainSingle().Which;
        error.Message.Should().Be(SchemaUri.RefusedMessage);
        error.SourceUri.Should().Be(root.AbsoluteUri);

        // A root, even where the catalog maps it to an address that can be used, and a source
        // that nothing refers to.
        var mapped = WithCatalog($"<uri name=\"{edge!.AbsoluteUri}\" uri=\"{RootUri.AbsoluteUri}\"/>");
        SchemaSource[] plain = [SchemaSource.FromText(Alone, RootUri)];
        var asRoot = () => SchemaCompiler.Compile([edge], SchemaAccessGate.SuppliedOnly, plain, mapped);
        var asSource = () => SchemaCompiler.Compile([RootUri], SchemaAccessGate.SuppliedOnly, [.. plain, SchemaSource.FromText(Alone, edge)]);
        foreach (var refused in new[] { asRoot, asSource })
        {
            error = refused.Should().Throw<SchemaCompilationException>().Which.Diagnostics.Should().ContainSingle().Which;
            error.Message.Should().Be(SchemaUri.RefusedMessage);
            error.SourceUri.Should().BeNull();
        }
    }

    [Fact]
    public void The_roots_keep_their_order_and_number_and_have_their_canonical_form()
    {
        var alone = new Uri("MEM://test/other/alone.xsd");
        var schema = SchemaCompiler.Compile([alone, RootUri, alone], SchemaAccessGate.SuppliedOnly,
            [SchemaSource.FromText(Main, RootUri), SchemaSource.FromText(Part, PartUri), SchemaSource.FromText(Alone, alone)]);
        schema.Roots.Select(r => r.OriginalString).Should()
            .Equal(alone.AbsoluteUri, RootUri.AbsoluteUri, alone.AbsoluteUri);
        schema.Documents.Should().HaveCount(3);
        schema.SourceDocuments.Should().BeEquivalentTo([alone.AbsoluteUri, RootUri.AbsoluteUri, PartUri.AbsoluteUri]);
    }

    [Fact]
    public void Documents_are_counted_before_they_are_read()
    {
        Dictionary<string, string> admitted = new()
        {
            [RootUri.AbsoluteUri] = Including("part.xsd", "./part.xsd", "other.xsd"),
            [PartUri.AbsoluteUri] = Including(),
            ["mem://test/schemas/other.xsd"] = Including(),
        };
        var gate = new RecordingGate(admitted);
        FluentActions.Invoking(() => SchemaCompiler.Compile([RootUri], gate, options: new SchemaCompileOptions { MaxDocuments = 2 }))
            .Should().Throw<SchemaCompilationException>()
            .Which.Diagnostics.Should().ContainSingle().Which.Message.Should().Contain("more than 2 documents");
        gate.Requests.Should().ContainSingle();

        SchemaCompiler.Compile([RootUri], new RecordingGate(admitted), options: new SchemaCompileOptions { MaxDocuments = 3 })
            .Documents.Should().HaveCount(3);
    }

    /// <summary>Short text only: the test gives the closure an allowance that is nearly nothing.</summary>
    [Fact]
    public async Task The_links_of_a_schema_take_from_one_allowance_and_a_repeated_link_does_not()
    {
        var root = new Uri("mem://test/" + new string('a', 200) + "/main.xsd");

        async Task<SchemaCompiler.Closure> ReadAsync(string[] locations)
        {
            var gate = new RecordingGate(new() { [root.AbsoluteUri] = Including(locations) });
            var closure = new SchemaCompiler.Closure(gate, null, SchemaCompileOptions.Default, new AddressAllowance(0));
            await closure.ReadAsync([root], SchemaCompiler.CanonicalRoots([root]), default);
            gate.Requests.Should().HaveCount(closure.Errors.Exists(e => e.Message == AddressAllowance.LimitMessage) ? 1 : 2);
            return closure;
        }

        var many = await ReadAsync([.. Enumerable.Range(10, 40).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture))]);
        many.Errors.Should().ContainSingle().Which.Should().Be(new SchemaDiagnostic(SchemaSeverity.Error, AddressAllowance.LimitMessage));

        // The one document they all name is not available, which is the only error.
        var repeated = await ReadAsync([.. Enumerable.Repeat("10", 40)]);
        repeated.Errors.Should().ContainSingle().Which.Message.Should().Contain("'10' is not available");
    }

    /// <summary>A space in the address of a document is still encoded where it is the base of a reference.</summary>
    [Fact]
    public void A_reference_resolves_against_the_encoded_address_of_the_document_it_is_in()
    {
        var part = new Uri("mem://test/schemas/a%20b%2Fc/part.xsd");
        var size = new Uri(part, "size.xsd");
        var schema = SchemaCompiler.Compile([RootUri], SchemaAccessGate.SuppliedOnly,
        [
            SchemaSource.FromText(Main.Replace("part.xsd", "a%20b%2Fc/part.xsd", StringComparison.Ordinal), RootUri),
            SchemaSource.FromText(Including("size.xsd"), part),
            SchemaSource.FromText(Part, size),
        ]);
        schema.Documents.Select(d => d.Uri.AbsoluteUri).Should().Equal(RootUri.AbsoluteUri, part.AbsoluteUri, size.AbsoluteUri);
        IsValid(schema, "<n xmlns='urn:m'>12</n>").Should().BeFalse();
    }

    /// <summary>A warning that carries no other exception is still a warning.</summary>
    [Fact]
    public void An_include_with_an_empty_location_is_still_a_warning()
    {
        const string text = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:e">
              <xs:include schemaLocation=""/>
              <xs:element name="e" type="xs:string"/>
            </xs:schema>
            """;
        var gate = new RecordingGate(new() { [RootUri.AbsoluteUri] = text });

        var schema = SchemaCompiler.Compile([RootUri], gate);

        schema.Warnings.Should().ContainSingle().Which.Severity.Should().Be(SchemaSeverity.Warning);
        gate.Requests.Should().ContainSingle();
    }

    // ── addresses that are equal as a Uri ──

    private static readonly Uri PartAlias = new("mem://test/schemas/part.xsd#x");

    /// <summary>Two addresses that the tests need to be equal, with different text, and to be accepted.</summary>
    private static void AssertEqualAddresses(Uri one, Uri two)
    {
        Assert.True(one.Equals(two) || two.Equals(one));
        Assert.NotEqual(one.AbsoluteUri, two.AbsoluteUri);
        Assert.NotNull(SchemaUri.Canonical(one));
        Assert.NotNull(SchemaUri.Canonical(two));
    }

    private static async Task<SchemaCompiler.Closure> ClosureAsync(Uri[] roots, SchemaSource[] sources,
        SchemaCompileOptions? options = null)
    {
        var closure = new SchemaCompiler.Closure(SchemaAccessGate.SuppliedOnly, sources, options ?? SchemaCompileOptions.Default);
        await closure.ReadAsync(roots, SchemaCompiler.CanonicalRoots(roots), default);
        closure.Errors.Should().BeEmpty();
        return closure;
    }

    private static IEnumerable<string> Text(IEnumerable<Uri> uris) => uris.Select(u => u.AbsoluteUri);

    private static void AssertNotTheSame(Uri[] roots, SchemaSource[] sources, SchemaCompileOptions? options = null)
    {
        Action[] loads =
        [
            () => SchemaCompiler.Compile(roots, SchemaAccessGate.SuppliedOnly, sources, options),
            () => SchemaCompiler.Read(roots, SchemaAccessGate.SuppliedOnly, sources, options),
        ];
        foreach (var load in loads)
            load.Should().Throw<SchemaCompilationException>().Which.Diagnostics.Should().ContainSingle().Which.Should()
                .Be(new SchemaDiagnostic(SchemaSeverity.Error, SchemaCompiler.Closure.EqualAddressesMessage));
    }

    [Fact]
    public async Task Links_to_equal_addresses_give_the_compiler_one_document()
    {
        AssertEqualAddresses(PartUri, PartAlias);
        SchemaSource[] sources =
        [
            SchemaSource.FromText(Main.Replace("""<xs:include schemaLocation="part.xsd"/>""",
                """<xs:include schemaLocation="part.xsd"/><xs:include schemaLocation="part.xsd#x"/>""", StringComparison.Ordinal), RootUri),
            SchemaSource.FromText(Part, PartUri),
            SchemaSource.FromText(Part, PartAlias),
        ];
        var closure = await ClosureAsync([RootUri], sources);
        Assert.Equal(PartUri.AbsoluteUri, closure.Resolved(RootUri, "part.xsd")!.AbsoluteUri);
        Assert.Equal(PartUri.AbsoluteUri, closure.Resolved(RootUri, "part.xsd#x")!.AbsoluteUri);

        var schema = await SchemaCompiler.CompileAsync([RootUri], SchemaAccessGate.SuppliedOnly, sources);
        Assert.Equal([RootUri.AbsoluteUri, PartUri.AbsoluteUri, PartAlias.AbsoluteUri], Text(schema.Documents.Select(d => d.Uri)));
        IsValid(schema, "<n xmlns='urn:m'>8</n>").Should().BeTrue();
        IsValid(schema, "<n xmlns='urn:m'>12</n>").Should().BeFalse();
    }

    [Fact]
    public async Task Roots_with_equal_addresses_give_the_compiler_one_document()
    {
        AssertEqualAddresses(PartUri, PartAlias);
        SchemaSource[] sources = [SchemaSource.FromText(Part, PartUri), SchemaSource.FromText(Part, PartAlias)];
        var closure = await ClosureAsync([PartAlias, PartUri], sources);
        Assert.Equal([PartAlias.AbsoluteUri, PartAlias.AbsoluteUri], Text(closure.MappedRoots));

        var schema = await SchemaCompiler.CompileAsync([PartAlias, PartUri], SchemaAccessGate.SuppliedOnly, sources);
        Assert.Equal([PartAlias.AbsoluteUri, PartUri.AbsoluteUri], Text(schema.Roots));
        Assert.Equal([PartAlias.AbsoluteUri, PartUri.AbsoluteUri], Text(schema.Documents.Select(d => d.Uri)));
    }

    [Fact]
    public async Task An_imported_namespace_with_an_equal_address_gives_the_compiler_one_document()
    {
        AssertEqualAddresses(PartUri, PartAlias);
        const string importer = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:i">
              <xs:import namespace="urn:m" schemaLocation="part.xsd"/>
              <xs:import namespace="urn:m"/>
            </xs:schema>
            """;
        var closure = await ClosureAsync([RootUri],
            [SchemaSource.FromText(importer, RootUri), SchemaSource.FromText(Part, PartUri), SchemaSource.FromText(Part, PartAlias)],
            WithCatalog($"<uri name=\"urn:m\" uri=\"{PartAlias.AbsoluteUri}\"/>"));
        Assert.Equal([PartUri.AbsoluteUri], Text(closure.ImportedByNamespace));
        Assert.Equal(3, closure.Documents.Count);
    }

    /// <summary>Fixed text, which is supplied. No file is opened.</summary>
    [Fact]
    public async Task Windows_paths_that_differ_in_letter_case_are_equal_addresses()
    {
        var one = new Uri("file:///C:/t/part.xsd");
        var two = new Uri("file:///C:/T/part.xsd");
        AssertEqualAddresses(one, two);
        var closure = await ClosureAsync([one, two], [SchemaSource.FromText(Part, one), SchemaSource.FromText(Part, two)]);
        Assert.Equal([one.AbsoluteUri, one.AbsoluteUri], Text(closure.MappedRoots));
        AssertNotTheSame([one, two], [SchemaSource.FromText(Part, one), SchemaSource.FromText(Alone, two)]);
    }

    [Fact]
    public async Task Other_paths_that_differ_in_letter_case_are_different_addresses()
    {
        var one = new Uri("file:///t/part.xsd");
        var two = new Uri("file:///T/part.xsd");
        Assert.False(one.Equals(two) || two.Equals(one));
        var closure = await ClosureAsync([one, two], [SchemaSource.FromText(Part, one), SchemaSource.FromText(Alone, two)]);
        Assert.Equal([one.AbsoluteUri, two.AbsoluteUri], Text(closure.MappedRoots));
    }

    [Fact]
    public void Documents_of_equal_addresses_must_have_the_same_content()
    {
        AssertEqualAddresses(PartUri, PartAlias);
        AssertNotTheSame([PartUri, PartAlias], [SchemaSource.FromText(Part, PartUri), SchemaSource.FromText(Alone, PartAlias)]);
    }

    // Two addresses that differ only in the user name. Both are supplied, and nothing is fetched.
    private static readonly Uri FirstUser = new("http://one@example.invalid/a.xsd");
    private static readonly Uri SecondUser = new("http://two@example.invalid/a.xsd");

    /// <summary>The content of all four documents is the same in pairs. Only what the links lead to differs.</summary>
    [Fact]
    public void Links_in_documents_of_equal_addresses_must_lead_to_the_same_documents()
    {
        AssertEqualAddresses(FirstUser, SecondUser);
        var first = new Uri("mem://test/first.xsd");
        var second = new Uri("mem://test/second.xsd");
        AssertNotTheSame([FirstUser, SecondUser],
            [
                SchemaSource.FromText(Including("b.xsd"), FirstUser),
                SchemaSource.FromText(Including("b.xsd"), SecondUser),
                SchemaSource.FromText(Including(), first),
                SchemaSource.FromText(Including(), second),
            ],
            WithCatalog($"<uri name=\"http://one@example.invalid/b.xsd\" uri=\"{first.AbsoluteUri}\"/>"
                + $"<uri name=\"http://two@example.invalid/b.xsd\" uri=\"{second.AbsoluteUri}\"/>"));
    }

    [Fact]
    public async Task Equal_addresses_in_a_cycle_give_the_compiler_one_cycle()
    {
        AssertEqualAddresses(FirstUser, SecondUser);
        var firstOther = new Uri(FirstUser, "b.xsd");
        var secondOther = new Uri(SecondUser, "b.xsd");
        AssertEqualAddresses(firstOther, secondOther);
        SchemaSource[] sources =
        [
            SchemaSource.FromText(Including("b.xsd"), FirstUser),
            SchemaSource.FromText(Including("b.xsd"), SecondUser),
            SchemaSource.FromText(Including("a.xsd"), firstOther),
            SchemaSource.FromText(Including("a.xsd"), secondOther),
        ];
        var closure = await ClosureAsync([FirstUser, SecondUser], sources);
        foreach (var uri in new[] { FirstUser, SecondUser })
            Assert.Equal(firstOther.AbsoluteUri, closure.Resolved(uri, "b.xsd")!.AbsoluteUri);
        foreach (var uri in new[] { firstOther, secondOther })
            Assert.Equal(FirstUser.AbsoluteUri, closure.Resolved(uri, "a.xsd")!.AbsoluteUri);
        Assert.Equal(4, closure.Documents.Count);
        (await SchemaCompiler.CompileAsync([FirstUser, SecondUser], SchemaAccessGate.SuppliedOnly, sources))
            .Documents.Should().HaveCount(4);
    }

    /// <summary>Whatever the result of one spelling is, that of two is the same.</summary>
    [Fact]
    public void An_include_and_a_redefinition_of_equal_addresses_are_like_those_of_one_address()
    {
        AssertEqualAddresses(PartUri, PartAlias);
        static string Result(string redefined)
        {
            var main = $"""
                <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:m" xmlns="urn:m" elementFormDefault="qualified">
                  <xs:include schemaLocation="part.xsd"/>
                  <xs:redefine schemaLocation="{redefined}">
                    <xs:simpleType name="size"><xs:restriction base="size"><xs:maxInclusive value="5"/></xs:restriction></xs:simpleType>
                  </xs:redefine>
                  <xs:element name="n" type="size"/>
                </xs:schema>
                """;
            try
            {
                var schema = SchemaCompiler.Compile([RootUri], SchemaAccessGate.SuppliedOnly,
                    [SchemaSource.FromText(main, RootUri), SchemaSource.FromText(Part, PartUri), SchemaSource.FromText(Part, PartAlias)]);
                return string.Join("\n", schema.Warnings.Select(w => $"{w.Severity} {w.Message}")
                    .Append($"{IsValid(schema, "<n xmlns='urn:m'>5</n>")} {IsValid(schema, "<n xmlns='urn:m'>8</n>")}"));
            }
            catch (SchemaCompilationException ex)
            {
                return string.Join("\n", ex.Diagnostics.Select(d => $"{d.Severity} {d.Message}"));
            }
        }

        Assert.Equal(Result("part.xsd"), Result("part.xsd#x"));
    }

    /// <summary>The included document has no namespace, and takes that of the document that includes it.</summary>
    [Fact]
    public void Included_documents_without_a_namespace_can_have_equal_addresses()
    {
        AssertEqualAddresses(PartUri, PartAlias);
        const string part = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
              <xs:simpleType name="size"><xs:restriction base="xs:integer"><xs:maxInclusive value="9"/></xs:restriction></xs:simpleType>
            </xs:schema>
            """;
        var schema = SchemaCompiler.Compile([RootUri], SchemaAccessGate.SuppliedOnly,
        [
            SchemaSource.FromText(Main.Replace("""<xs:include schemaLocation="part.xsd"/>""",
                """<xs:include schemaLocation="part.xsd"/><xs:include schemaLocation="part.xsd#x"/>""", StringComparison.Ordinal), RootUri),
            SchemaSource.FromText(part, PartUri),
            SchemaSource.FromText(part, PartAlias),
        ]);
        schema.Documents.Should().HaveCount(3);
        IsValid(schema, "<n xmlns='urn:m'>8</n>").Should().BeTrue();
        IsValid(schema, "<n xmlns='urn:m'>12</n>").Should().BeFalse();
    }

    /// <summary>A limit on a length in characters makes the compiler process the documents again.</summary>
    [Fact]
    public void Documents_of_equal_addresses_can_be_processed_again()
    {
        AssertEqualAddresses(PartUri, PartAlias);
        const string part = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:m" xmlns="urn:m">
              <xs:simpleType name="size"><xs:restriction base="xs:string"><xs:maxLength value="2"/></xs:restriction></xs:simpleType>
            </xs:schema>
            """;
        var schema = SchemaCompiler.Compile([RootUri], SchemaAccessGate.SuppliedOnly,
        [
            SchemaSource.FromText(Main.Replace("""<xs:include schemaLocation="part.xsd"/>""",
                """<xs:include schemaLocation="part.xsd"/><xs:include schemaLocation="part.xsd#x"/>""", StringComparison.Ordinal), RootUri),
            SchemaSource.FromText(part, PartUri),
            SchemaSource.FromText(part, PartAlias),
        ]);
        schema.Documents.Should().HaveCount(3);
        // Two characters, each of which is two UTF-16 code units.
        IsValid(schema, "<n xmlns='urn:m'>😀😀</n>").Should().BeTrue();
        IsValid(schema, "<n xmlns='urn:m'>abc</n>").Should().BeFalse();
    }

    /// <summary>Both roots, and what each of them redefines, are equal in pairs, and the new definition is the one in use.</summary>
    [Fact]
    public void Documents_of_equal_addresses_can_redefine_documents_of_equal_addresses()
    {
        AssertEqualAddresses(FirstUser, SecondUser);
        const string main = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:m" xmlns="urn:m" elementFormDefault="qualified">
              <xs:redefine schemaLocation="part.xsd">
                <xs:simpleType name="size"><xs:restriction base="size"><xs:maxInclusive value="5"/></xs:restriction></xs:simpleType>
              </xs:redefine>
              <xs:element name="n" type="size"/>
            </xs:schema>
            """;
        var schema = SchemaCompiler.Compile([FirstUser, SecondUser], SchemaAccessGate.SuppliedOnly,
        [
            SchemaSource.FromText(main, FirstUser),
            SchemaSource.FromText(main, SecondUser),
            SchemaSource.FromText(Part, new Uri(FirstUser, "part.xsd")),
            SchemaSource.FromText(Part, new Uri(SecondUser, "part.xsd")),
        ]);
        schema.Documents.Should().HaveCount(4);
        IsValid(schema, "<n xmlns='urn:m'>5</n>").Should().BeTrue();
        IsValid(schema, "<n xmlns='urn:m'>8</n>").Should().BeFalse();
    }

    // ── what a catalog chooses and what is referred to ──

    /// <summary>The catalog is at a file address, against which its target has no canonical form. Nothing is opened for it.</summary>
    [Theory]
    [InlineData("root")]
    [InlineData("link")]
    [InlineData("namespace")]
    public void A_target_of_the_catalog_that_cannot_be_made_again_is_refused_and_not_named(string how)
    {
        var catalogUri = new Uri("file:///t/catalog.xml");
        Uri.TryCreate(catalogUri, "//b.xsd", out var edge).Should().BeTrue();
        if (SchemaUri.Canonical(edge!) is not null)
        {
            OperatingSystem.IsLinux().Should().BeFalse("this address has no canonical form on Linux");
            return;
        }
        var (name, text) = how switch
        {
            "root" => (RootUri.AbsoluteUri, Alone),
            "link" => ("part.xsd", Including("part.xsd")),
            _ => ("urn:a", """
                <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:i"><xs:import namespace="urn:a"/></xs:schema>
                """),
        };
        var catalog = XmlCatalog.Load([catalogUri], SchemaAccessGate.SuppliedOnly, [SchemaSource.FromText(
            $"<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><uri name=\"{name}\" uri=\"//b.xsd\"/></catalog>", catalogUri)]);
        // The gate would give every document, also the one that is next to the root.
        var gate = new RecordingGate(new()
        {
            [RootUri.AbsoluteUri] = text,
            [PartUri.AbsoluteUri] = Part,
            [edge!.AbsoluteUri] = Part,
        });

        var act = () => SchemaCompiler.Compile([RootUri], gate, options: new SchemaCompileOptions { Catalog = catalog });

        var thrown = act.Should().Throw<SchemaCompilationException>().Which;
        thrown.Message.Should().NotContain("b.xsd");
        thrown.Diagnostics.Should().ContainSingle().Which.Should().Be(new SchemaDiagnostic(SchemaSeverity.Error,
            SchemaUri.RefusedMessage, how == "root" ? null : RootUri.AbsoluteUri));
        gate.Requests.Select(r => r.Uri.AbsoluteUri).Should().Equal(how == "root" ? [] : new[] { RootUri.AbsoluteUri });
    }

    [Theory]
    [InlineData("""<xs:redefine schemaLocation="part.xsd"/>""")]
    [InlineData("""<xs:import namespace="urn:p" schemaLocation="part.xsd"/>""")]
    public void A_document_that_is_redefined_or_imported_and_is_not_well_formed_fails_the_compilation(string reference)
    {
        var root = $"<xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\" targetNamespace=\"urn:m\">{reference}</xs:schema>";
        var act = () => SchemaCompiler.Compile([RootUri], SchemaAccessGate.SuppliedOnly,
            [SchemaSource.FromText(root, RootUri), SchemaSource.FromText("<xs:schema", PartUri)]);
        act.Should().Throw<SchemaCompilationException>()
            .Which.Diagnostics.Should().ContainSingle().Which.SourceUri.Should().Be(PartUri.AbsoluteUri);
    }

    /// <summary>Nothing uses the document, so only the document itself can make this fail.</summary>
    [Fact]
    public void A_document_that_is_referred_to_and_is_not_a_schema_fails_the_compilation()
    {
        var act = () => SchemaCompiler.Compile([RootUri], SchemaAccessGate.SuppliedOnly,
            [SchemaSource.FromText(Including("part.xsd"), RootUri), SchemaSource.FromText("<x/>", PartUri)]);
        act.Should().Throw<SchemaCompilationException>()
            .Which.Diagnostics.Should().Contain(d => d.Severity == SchemaSeverity.Error);
    }

    [Fact]
    public async Task The_stream_of_a_document_is_closed()
    {
        using var stream = new CountingStream(System.Text.Encoding.UTF8.GetBytes(Alone));
        await SchemaCompiler.CompileAsync([RootUri], SchemaAccessGate.SuppliedOnly,
            [SchemaSource.FromStore(RootUri, _ => new ValueTask<Stream>(stream), "1")]);
        stream.Closed.Should().BeTrue();
    }

    [Fact]
    public async Task An_exception_where_a_stream_is_closed_takes_the_place_of_the_size_error()
    {
        var failure = new IOException("closing");
        using var stream = new CountingStream(30) { Closing = () => throw failure };
        var act = async () => await SchemaCompiler.CompileAsync([RootUri], SchemaAccessGate.SuppliedOnly,
            [SchemaSource.FromStore(RootUri, _ => new ValueTask<Stream>(stream), "1")],
            new SchemaCompileOptions { MaxDocumentBytes = 10 });
        (await act.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(failure);
    }

    // ── documents that are added to a set ──

    [Fact]
    public void Documents_are_added_to_a_set_that_is_not_compiled()
    {
        var set = new XmlSchemaSet();
        var refused = SchemaCompiler.Read([RootUri], SchemaAccessGate.SuppliedOnly,
            [SchemaSource.FromText(Main, RootUri), SchemaSource.FromText(Part, PartUri)]).AddTo(set, "urn:m");
        refused.Should().BeEmpty();
        set.Contains("urn:m").Should().BeTrue();
        set.IsCompiled.Should().BeFalse();
        set.Compile();
        set.GlobalElements.Count.Should().Be(1);
    }

    [Fact]
    public void A_well_formed_document_that_is_not_a_schema_is_not_added_to_a_set()
    {
        var documents = SchemaCompiler.Read([RootUri], SchemaAccessGate.SuppliedOnly, [SchemaSource.FromText("<x/>", RootUri)]);
        FluentActions.Invoking(() => documents.AddTo(new XmlSchemaSet(), null)).Should().Throw<XmlSchemaException>();
    }

    // ── what the schema compiler is given ──

    private static async Task<(SchemaCompiler.LoadedOnlyResolver Resolver, XmlSchemaSet Set)> ResolverAsync()
    {
        var closure = new SchemaCompiler.Closure(SchemaAccessGate.SuppliedOnly,
            [SchemaSource.FromText(Main, RootUri), SchemaSource.FromText(Part, PartUri)], SchemaCompileOptions.Default);
        await closure.ReadAsync([RootUri], SchemaCompiler.CanonicalRoots([RootUri]), default);
        closure.Errors.Should().BeEmpty();
        var set = new XmlSchemaSet();
        return (new SchemaCompiler.LoadedOnlyResolver(closure, set), set);
    }

    [Fact]
    public async Task A_link_that_was_read_gives_its_document_as_a_reader_with_its_address()
    {
        var (resolver, set) = await ResolverAsync();
        var uri = resolver.ResolveUri(RootUri, "part.xsd");
        uri.Should().BeSameAs(resolver.ResolveUri(RootUri, "part.xsd"));
#pragma warning disable CA1849 // this is the method the schema compiler calls; the resolver has no asynchronous one
        using var reader = (XmlReader)resolver.GetEntity(uri, null, null)!;
#pragma warning restore CA1849
        reader.BaseURI.Should().Be(PartUri.AbsoluteUri);
        reader.NameTable.Should().BeSameAs(set.NameTable);
        resolver.NotLoaded.Should().BeEmpty();
        resolver.Run(() => { });
    }

    [Fact]
    public async Task What_was_not_read_is_refused_and_the_first_refusal_is_kept()
    {
        var (resolver, _) = await ResolverAsync();
        Action[] refused =
        [
            () => resolver.ResolveUri(RootUri, "./part.xsd"), // another way to write it, which no document has
            () => resolver.ResolveUri(null, "part.xsd"),
            () => resolver.ResolveUri(RootUri, null),
            () => resolver.GetEntity(new Uri("mem://test/unknown.xsd"), null, null),
        ];
        foreach (var act in refused)
        {
            act.Should().Throw<XmlException>().WithMessage(SchemaCompiler.LoadedOnlyResolver.NotLoadedMessage);
            resolver.NotLoaded.Should().ContainSingle().Which.Should()
                .Be(new SchemaDiagnostic(SchemaSeverity.Error, SchemaCompiler.LoadedOnlyResolver.NotLoadedMessage));
        }
        // A refusal is not an exception to throw again.
        resolver.Run(() => { });
    }

    [Fact]
    public async Task Any_other_exception_is_thrown_after_the_step_whatever_the_step_does()
    {
        var (resolver, _) = await ResolverAsync();
        Exception? kept = null;
        void Fail()
        {
            try
            {
                resolver.GetEntity(null!, null, null);
            }
            catch (ArgumentNullException ex)
            {
                kept = ex;
            }
        }

        FluentActions.Invoking(() => resolver.Run(Fail)).Should().Throw<ArgumentNullException>().Which.Should().BeSameAs(kept);
        FluentActions.Invoking(() => resolver.Run(() => throw new InvalidOperationException("the step")))
            .Should().Throw<ArgumentNullException>();

        var (other, _) = await ResolverAsync();
        FluentActions.Invoking(() => other.Run(() => throw new InvalidOperationException("the step")))
            .Should().Throw<InvalidOperationException>();
    }
}
