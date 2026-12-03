using PhoenixmlDb.Core.Schema;
using Xunit;

#pragma warning disable CA2007 // xUnit runs tests without a synchronization context

namespace PhoenixmlDb.Core.Tests.Schema;

/// <summary>Two catalogs have one <see cref="XmlCatalog.Identity"/> only when they say the same.</summary>
public sealed class XmlCatalogIdentityTests
{
    private static readonly Uri Top = new("mem://catalog/top");
    private static readonly Uri First = new("mem://catalog/first");
    private static readonly Uri Second = new("mem://catalog/second");

    private static SchemaSource Catalog(Uri uri, string entries) => SchemaSource.FromText(
        $"<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\">{entries}</catalog>", uri);

    private static string Delegate(string start, Uri catalog)
        => $"<delegateURI uriStartString=\"{start}\" catalog=\"{catalog.AbsoluteUri}\"/>";

    private static async Task<XmlCatalog> Load(string entries)
        => await XmlCatalog.LoadAsync([Top], SchemaAccessGate.SuppliedOnly,
        [
            Catalog(Top, entries),
            Catalog(First, "<uri name=\"urn:c:name\" uri=\"mem://target/first\"/>"),
            Catalog(Second, "<uri name=\"urn:c:name\" uri=\"mem://target/second\"/>"),
        ]);

    [Fact]
    public async Task A_catalog_that_is_named_again_is_told_from_another_one()
    {
        var start = Delegate("urn:a:", First) + Delegate("urn:b:", Second);
        var first = await Load(start + Delegate("urn:c:", First));
        var second = await Load(start + Delegate("urn:c:", Second));

        Assert.Equal("mem://target/first", first.ResolveUri("urn:c:name")?.AbsoluteUri);
        Assert.Equal("mem://target/second", second.ResolveUri("urn:c:name")?.AbsoluteUri);
        Assert.NotEqual(first.Identity, second.Identity);
    }

    [Fact]
    public async Task Equal_catalogs_that_are_loaded_separately_have_one_identity()
    {
        var entries = Delegate("urn:a:", First) + Delegate("urn:b:", Second) + Delegate("urn:c:", First);
        Assert.Equal((await Load(entries)).Identity, (await Load(entries)).Identity);
    }

    [Fact]
    public async Task A_catalog_that_delegates_to_itself_has_an_identity()
    {
        var entries = Delegate("urn:a:", Top);
        Assert.Equal((await Load(entries)).Identity, (await Load(entries)).Identity);
        Assert.NotEqual((await Load(entries)).Identity, (await Load(Delegate("urn:a:", First))).Identity);
    }

    [Fact]
    public void Every_catalog_has_an_identity_of_the_same_form()
    {
        Assert.StartsWith("catalog2:", XmlCatalog.Empty.Identity, StringComparison.Ordinal);
        Assert.Equal("catalog2:".Length + 64, XmlCatalog.Empty.Identity.Length);
    }

    /// <summary>Each differs from the first in one thing that an entry says.</summary>
    [Fact]
    public async Task Everything_an_entry_says_is_part_of_the_identity()
    {
        string[] entries =
        [
            "<public publicId=\"a\" uri=\"mem://t/x\"/>",
            "<public publicId=\"b\" uri=\"mem://t/x\"/>",
            "<public publicId=\"a\" uri=\"mem://t/y\"/>",
            "<group prefer=\"system\"><public publicId=\"a\" uri=\"mem://t/x\"/></group>",
            "<uri name=\"a\" uri=\"mem://t/x\"/>",
            "<public publicId=\"a\" uri=\"mem://t/x\"/><public publicId=\"a\" uri=\"mem://t/x\"/>",
            "<delegatePublic publicIdStartString=\"a\" catalog=\"mem://catalog/first\"/>",
            "",
        ];
        var identities = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
            Assert.True(identities.Add((await Load(entry)).Identity), entry);
    }

    [Fact]
    public async Task The_same_entries_in_one_file_or_in_two_are_told_apart()
    {
        const string one = "<uri name=\"urn:c:name\" uri=\"mem://target/first\"/>";
        var together = await Load(one);
        var apart = await Load($"<nextCatalog catalog=\"{First.AbsoluteUri}\"/>");

        Assert.Equal(together.ResolveUri("urn:c:name"), apart.ResolveUri("urn:c:name"));
        Assert.NotEqual(together.Identity, apart.Identity);
    }

    /// <summary>The longer spelling takes more from an allowance, so one schema could be within it and not the other.</summary>
    [Fact]
    public async Task Targets_that_are_only_spelled_in_another_way_are_told_apart()
    {
        var plain = await Load("<uri name=\"a\" uri=\"file:///t/x\"/>");
        var longer = await Load("<uri name=\"a\" uri=\"file:///t/y/../x\"/>");
        var (first, second) = (plain.ResolveUri("a")!, longer.ResolveUri("a")!);
        Assert.Equal(first.AbsoluteUri, second.AbsoluteUri);
        Assert.Equal("file:///t/x", first.OriginalString);
        Assert.Equal("file:///t/y/../x", second.OriginalString);

        var enough = AddressAllowance.PerAddress + AddressAllowance.LengthOf(first);
        Assert.Equal(SelectionKind.Found, plain.Select("a", new AddressAllowance(enough), default).Kind);
        Assert.Equal(SelectionKind.OverLimit, longer.Select("a", new AddressAllowance(enough), default).Kind);
        Assert.NotEqual(plain.Identity, longer.Identity);
    }

    /// <summary>
    /// Two targets with one absolute URI, of which only one can be made again. The public lookup
    /// gives both as they are.
    /// </summary>
    [Fact]
    public async Task A_target_that_is_refused_is_told_from_one_that_is_not()
    {
        var root = new Uri("file:///t/catalog.xml");
        Assert.True(Uri.TryCreate(root, "//b.xsd", out var edge));
        if (SchemaUri.Canonical(edge) is not null)
        {
            Assert.False(OperatingSystem.IsLinux());
            return;
        }

        async Task<XmlCatalog> With(string target) => await XmlCatalog.LoadAsync([root], SchemaAccessGate.SuppliedOnly,
            [Catalog(root, $"<uri name=\"a\" uri=\"{target}\"/>")]);
        var refused = await With("//b.xsd");
        var accepted = await With(edge.AbsoluteUri);

        Assert.Equal(edge.AbsoluteUri, refused.ResolveUri("a")?.AbsoluteUri);
        Assert.Equal(edge.AbsoluteUri, accepted.ResolveUri("a")?.AbsoluteUri);
        Assert.NotNull(SchemaUri.Canonical(accepted.ResolveUri("a")!));
        Assert.NotEqual(refused.Identity, accepted.Identity);
    }
}
