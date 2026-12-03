using PhoenixmlDb.Core.Schema;
using Xunit;

#pragma warning disable CA2007 // xUnit runs tests without a synchronization context

namespace PhoenixmlDb.Core.Tests.Schema;

/// <summary>A short stream of spaces, or of the bytes it is given, that records what it is asked for.</summary>
internal sealed class CountingStream(byte[] content, int mostAtOnce = int.MaxValue) : Stream
{
    public CountingStream(int length, int mostAtOnce = int.MaxValue)
        : this(Enumerable.Repeat((byte)' ', length).ToArray(), mostAtOnce)
    {
    }

    /// <summary>The number of bytes each read asked for.</summary>
    public List<int> Asked { get; } = [];

    /// <summary>The number of bytes that were returned.</summary>
    public int Taken { get; private set; }

    /// <summary>Called before each read, after the first one, with what was returned so far.</summary>
    public Action<int>? Again { get; init; }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => Taken; set => throw new NotSupportedException(); }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (Asked.Count > 0)
            Again?.Invoke(Taken);
        cancellationToken.ThrowIfCancellationRequested();
        Asked.Add(buffer.Length);
        var count = Math.Min(Math.Min(buffer.Length, mostAtOnce), content.Length - Taken);
        content.AsSpan(Taken, count).CopyTo(buffer.Span);
        Taken += count;
        return new ValueTask<int>(count);
    }

    /// <summary>Whether it has been closed.</summary>
    public bool Closed { get; private set; }

    /// <summary>Called the first time it is closed.</summary>
    public Action? Closing { get; init; }

    protected override void Dispose(bool disposing)
    {
        var first = !Closed;
        Closed = true;
        base.Dispose(disposing);
        if (first)
            Closing?.Invoke();
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>A stream whose every read says that it returned <paramref name="returned"/> bytes. It writes none.</summary>
internal sealed class WrongCountStream(int returned) : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => new(returned);
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>
/// The canonical form of an address, and the limits on the addresses that are made and on what
/// is read.
/// </summary>
public sealed class SchemaAddressTests
{
    private static readonly Uri Base = new("mem://t/a/");

    [Theory]
    [InlineData(10, 20, 9, "Complete")]
    [InlineData(10, 20, 10, "Complete")]
    [InlineData(10, 20, 11, "DocumentTooLarge")]
    [InlineData(10, 20, 15, "DocumentTooLarge")]
    [InlineData(10, 10, 11, "DocumentTooLarge")]
    [InlineData(20, 10, 10, "Complete")]
    [InlineData(20, 10, 11, "TotalTooLarge")]
    [InlineData(20, 10, 25, "TotalTooLarge")]
    [InlineData(0, 10, 0, "Complete")]
    [InlineData(0, 10, 1, "DocumentTooLarge")]
    [InlineData(10, 0, 0, "Complete")]
    [InlineData(10, 0, 1, "TotalTooLarge")]
    [InlineData(-1, 10, 0, "Complete")]
    [InlineData(-1, 10, 2, "DocumentTooLarge")]
    [InlineData(10, -1, 2, "TotalTooLarge")]
    [InlineData(long.MinValue, long.MinValue, 1, "DocumentTooLarge")]
    [InlineData(long.MaxValue, long.MaxValue, 3, "Complete")]
    public async Task At_most_one_byte_more_than_a_limit_is_read(long document, long total, int length, string expected)
    {
        var allowed = Math.Max(0, Math.Min(document, total));
        foreach (var mostAtOnce in new[] { 1, 4, int.MaxValue })
        {
            using var stream = new CountingStream(length, mostAtOnce);
            var (result, content) = await new ReadBudget(document, total).ReadAsync(stream, default);

            Assert.Equal(expected, result.ToString());
            Assert.Equal(result == ReadResult.Complete ? length : 0, content.Length);
            Assert.Equal(Math.Min(length, allowed + 1 > 0 ? allowed + 1 : long.MaxValue), stream.Taken);
            if (allowed < 100)
                Assert.All(stream.Asked, asked => Assert.InRange(asked, 1, (int)allowed + 1));
        }
    }

    [Fact]
    public async Task Every_byte_that_was_returned_counts_in_the_total()
    {
        var budget = new ReadBudget(4, 14);
        using var tooLarge = new CountingStream(9);
        Assert.Equal(ReadResult.DocumentTooLarge, (await budget.ReadAsync(tooLarge, default)).Result);
        Assert.Equal(5, tooLarge.Taken); // one more than the limit

        var failure = new IOException("the stream");
        using var failing = new CountingStream(4, 3) { Again = _ => throw failure };
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(async () => await budget.ReadAsync(failing, default)));
        Assert.Equal(3, failing.Taken);

        // 6 of the 14 are left.
        using var four = new CountingStream(4);
        Assert.Equal(ReadResult.Complete, (await budget.ReadAsync(four, default)).Result);
        using var two = new CountingStream(2);
        Assert.Equal(ReadResult.Complete, (await budget.ReadAsync(two, default)).Result);
        using var one = new CountingStream(1);
        Assert.Equal(ReadResult.TotalTooLarge, (await budget.ReadAsync(one, default)).Result);
    }

    [Fact]
    public async Task A_read_is_cancelled_between_two_reads_of_its_stream()
    {
        using var source = new CancellationTokenSource();
        using var stream = new CountingStream(4, 2) { Again = _ => source.Cancel() };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await new ReadBudget(10, 10).ReadAsync(stream, source.Token));
        Assert.Equal(2, stream.Taken);
    }

    /// <summary>The read asks for 5 bytes, and the stream says that it returned 7. They count.</summary>
    [Fact]
    public async Task More_bytes_than_were_asked_for_are_over_the_limit_and_count()
    {
        var budget = new ReadBudget(4, 10);
        using var wrong = new WrongCountStream(7);
        var (result, content) = await budget.ReadAsync(wrong, default);
        Assert.Equal(ReadResult.DocumentTooLarge, result);
        Assert.Empty(content);

        using var three = new CountingStream(3);
        Assert.Equal(ReadResult.Complete, (await budget.ReadAsync(three, default)).Result);
        using var one = new CountingStream(1);
        Assert.Equal(ReadResult.TotalTooLarge, (await budget.ReadAsync(one, default)).Result);
    }

    /// <summary>No read may return such a number. It is refused before it is used, and does not count.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(81_921)]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    public async Task A_number_of_bytes_that_cannot_be_is_an_exception(int returned)
    {
        var budget = new ReadBudget(4, 4);
        using var wrong = new WrongCountStream(returned);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await budget.ReadAsync(wrong, default));

        using var four = new CountingStream(4);
        Assert.Equal(ReadResult.Complete, (await budget.ReadAsync(four, default)).Result);
    }

    private static int BaseLength => AddressAllowance.LengthOf(Base);

    [Theory]
    [InlineData("mem://test/schemas/main.xsd")]
    [InlineData("MEM://test/schemas/main.xsd")]
    [InlineData("urn:test:schemas/main.xsd")]
    [InlineData("stored:///@orders.xsd/3/parts/more.xsd")]
    [InlineData("http://example.invalid/a%20b.xsd?q=1#f")]
    public void An_ordinary_address_has_a_canonical_form(string address)
    {
        var uri = new Uri(address);
        var canonical = SchemaUri.Canonical(uri);

        Assert.NotNull(canonical);
        Assert.Equal(uri.AbsoluteUri, canonical.AbsoluteUri);
        Assert.Equal(uri.AbsoluteUri, canonical.OriginalString);
    }

    [Fact]
    public void A_host_address_within_the_limit_is_not_too_long()
    {
        Assert.NotNull(SchemaUri.CanonicalHostUri(Base, out var tooLong));
        Assert.False(tooLong);
    }

    [Fact]
    public void A_charge_takes_exactly_what_is_allowed()
    {
        var allowance = new AddressAllowance(10);
        Assert.True(allowance.TryCharge(4));
        Assert.False(allowance.TryCharge(7));
        // What was refused was not taken.
        Assert.True(allowance.TryCharge(6));
        Assert.False(allowance.TryCharge(1));
        Assert.True(allowance.TryCharge(0));
    }

    [Fact]
    public void What_is_read_adds_to_the_allowance()
    {
        var allowance = new AddressAllowance(0);
        Assert.False(allowance.TryCharge(1));
        allowance.AddRead(2);
        Assert.True(allowance.TryCharge(8));
        Assert.False(allowance.TryCharge(1));
    }

    [Fact]
    public void What_is_read_does_not_overflow()
    {
        var allowance = new AddressAllowance();
        allowance.AddRead(long.MaxValue);
        allowance.AddRead(long.MaxValue);
        Assert.True(allowance.TryCharge(long.MaxValue));
        Assert.False(allowance.TryCharge(1));
    }

    [Fact]
    public void An_address_costs_its_base_its_text_and_a_fixed_part()
    {
        var cost = AddressAllowance.PerAddress + BaseLength + 1;
        var enough = new AddressAllowance(cost);
        Assert.Equal(AddressResult.Made, enough.TryMake(Base, BaseLength, "b", out var made, out var length));
        Assert.Equal("mem://t/a/b", made!.AbsoluteUri);
        Assert.Equal(AddressAllowance.LengthOf(made), length);
        Assert.False(enough.TryCharge(1));

        var short1 = new AddressAllowance(cost - 1);
        Assert.Equal(AddressResult.OverLimit, short1.TryMake(Base, BaseLength, "b", out made, out length));
        Assert.Null(made);
        Assert.Equal(0, length);
    }

    [Fact]
    public void An_address_that_grows_when_it_is_made_costs_the_rest_too()
    {
        // A character outside ASCII is longer in the form that is compared.
        const string value = "é";
        var expected = AddressAllowance.PerAddress + BaseLength + value.Length;
        Assert.True(Uri.TryCreate(Base, value, out var result));
        var more = AddressAllowance.LengthOf(result) - (BaseLength + value.Length);
        Assert.True(more > 0);

        Assert.Equal(AddressResult.OverLimit,
            new AddressAllowance(expected + more - 1).TryMake(Base, BaseLength, value, out var made, out _));
        Assert.Null(made);
        Assert.Equal(AddressResult.Made,
            new AddressAllowance(expected + more).TryMake(Base, BaseLength, value, out _, out _));
    }

    [Fact]
    public void Text_that_makes_no_address_costs_the_same()
    {
        const string value = "http://[";
        var allowance = new AddressAllowance(AddressAllowance.PerAddress + BaseLength + value.Length);
        Assert.Equal(AddressResult.NotUri, allowance.TryMake(Base, BaseLength, value, out var made, out _));
        Assert.Null(made);
        Assert.False(allowance.TryCharge(1));
    }

    /// <summary>The length given for the base decides, so no long text is needed.</summary>
    [Fact]
    public void A_base_that_is_too_long_is_over_the_limit_and_costs_nothing()
    {
        var allowance = new AddressAllowance(1);
        Assert.Equal(AddressResult.OverLimit,
            allowance.TryMake(Base, AddressAllowance.MaxLength + 1, "b", out var made, out _));
        Assert.Null(made);
        Assert.True(allowance.TryCharge(1));
    }

    [Fact]
    public void A_failure_where_the_two_together_are_too_long_is_over_the_limit()
    {
        var allowance = new AddressAllowance();
        Assert.Equal(AddressResult.OverLimit,
            allowance.TryMake(Base, AddressAllowance.MaxLength, "http://[", out var made, out _));
        Assert.Null(made);
    }
}
