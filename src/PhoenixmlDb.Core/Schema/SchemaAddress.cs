using System.Buffers.Binary;
using System.Security.Cryptography;

namespace PhoenixmlDb.Core.Schema;

/// <summary>
/// Adds values to a hash so that different values never give the same bytes: a number as four
/// bytes, little-endian, and a text as its length and then its UTF-16 code units, each as two
/// bytes, little-endian. No code unit is replaced.
/// </summary>
internal static class SchemaHash
{
    internal static void Append(IncrementalHash hash, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        hash.AppendData(bytes);
    }

    internal static void Append(IncrementalHash hash, string text)
    {
        Append(hash, text.Length);
        Span<byte> bytes = stackalloc byte[512];
        var at = 0;
        while (at < text.Length)
        {
            var count = Math.Min(text.Length - at, bytes.Length / 2);
            for (var i = 0; i < count; i++)
                BinaryPrimitives.WriteUInt16LittleEndian(bytes[(2 * i)..], text[at + i]);
            hash.AppendData(bytes[..(2 * count)]);
            at += count;
        }
    }
}

/// <summary>The one form in which the layer names a schema document or a catalog file.</summary>
internal static class SchemaUri
{
    /// <summary>The text of the failure for an address with no canonical form. It does not name the address.</summary>
    internal const string RefusedMessage = "An address cannot be used safely.";

    /// <summary>
    /// The URI made again from its <see cref="Uri.AbsoluteUri"/>, or null when that is not the
    /// same address. Two URIs with one <see cref="Uri.AbsoluteUri"/> so have one canonical form.
    /// </summary>
    internal static Uri? Canonical(Uri uri)
    {
        var text = uri.AbsoluteUri;
        return Uri.TryCreate(text, UriKind.Absolute, out var made)
            && made.AbsoluteUri == text && made.IsFile == uri.IsFile
            && (!made.IsFile || made.LocalPath == uri.LocalPath) ? made : null;
    }

    /// <summary>
    /// The canonical form of a URI the host gives, or null when it has none or is longer than
    /// <see cref="AddressAllowance.MaxLength"/>, which <paramref name="tooLong"/> tells apart.
    /// </summary>
    internal static Uri? CanonicalHostUri(Uri uri, out bool tooLong)
    {
        tooLong = AddressAllowance.LengthOf(uri) > AddressAllowance.MaxLength;
        return tooLong ? null : Canonical(uri);
    }
}

/// <summary>How <see cref="ReadBudget.ReadAsync"/> ended.</summary>
internal enum ReadResult
{
    /// <summary>The whole document was read, within both limits.</summary>
    Complete,

    /// <summary>It is over the limit for one document.</summary>
    DocumentTooLarge,

    /// <summary>It is over what is left for all documents together.</summary>
    TotalTooLarge,
}

/// <summary>
/// Reads the documents of one schema closure or one catalog load within their two size limits.
/// Every byte a stream returns counts in the total, also where its read then fails. At most one
/// byte more than a document may have is asked for, which tells whether it has more. A limit
/// that is zero or less allows an empty document only. Not safe for concurrent use.
/// </summary>
internal sealed class ReadBudget(long maxDocumentBytes, long maxTotalBytes)
{
    private const int ChunkLength = 81920;

    private long _total;

    /// <summary>
    /// Reads one document. The content is empty unless the result is
    /// <see cref="ReadResult.Complete"/>. Of two limits that are equally low, the one for a
    /// document is reported.
    /// </summary>
    internal async ValueTask<(ReadResult Result, byte[] Content)> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        // Never negative, so nothing below overflows.
        var left = maxTotalBytes <= _total ? 0 : maxTotalBytes - _total;
        var allowed = Math.Min(Math.Max(maxDocumentBytes, 0), left);
        using var buffer = new MemoryStream();
        var chunk = new byte[ChunkLength];
        while (true)
        {
            // What was kept is never more than is allowed, so this asks for at least one byte.
            var most = (int)Math.Min(chunk.Length - 1L, allowed - buffer.Length) + 1;
            var count = await stream.ReadAsync(chunk.AsMemory(0, most), cancellationToken).ConfigureAwait(false);
            if (count == 0)
                return (ReadResult.Complete, buffer.ToArray());
            var read = chunk.AsMemory(0, count);
            _total += count;
            if (buffer.Length + count > allowed)
                return (Math.Max(maxDocumentBytes, 0) <= left ? ReadResult.DocumentTooLarge : ReadResult.TotalTooLarge, []);
            await buffer.WriteAsync(read, cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>What <see cref="AddressAllowance.TryMake"/> did.</summary>
internal enum AddressResult
{
    /// <summary>The address was made.</summary>
    Made,

    /// <summary>The text does not make an address.</summary>
    NotUri,

    /// <summary>An address is too long, or the allowance is used up.</summary>
    OverLimit,
}

/// <summary>
/// Limits the addresses one catalog load or one schema closure makes: the length of each, and
/// the length of all of them together. The second limit grows with what has been read. Every
/// attempt counts, whether or not it makes an address. Not safe for concurrent use.
/// </summary>
internal sealed class AddressAllowance
{
    /// <summary>The most characters one address may have.</summary>
    internal const int MaxLength = 65_519;

    /// <summary>What is allowed before anything has been read.</summary>
    internal const long Start = 16_777_216;

    /// <summary>What each byte adds, of a document that was read within its limits.</summary>
    internal const long PerByte = 4;

    /// <summary>What each attempt costs besides its text.</summary>
    internal const long PerAddress = 64;

    /// <summary>The text of a limit failure. It names no address.</summary>
    internal const string LimitMessage =
        "An address is too long, or the addresses come to more than the limit.";

    private readonly long _start;
    private long _read;
    private long _used;

    internal AddressAllowance() : this(Start)
    {
    }

    /// <summary>For tests: another value in place of <see cref="Start"/>.</summary>
    internal AddressAllowance(long start) => _start = start;

    /// <summary>The length that counts for an address: that of its longer form.</summary>
    internal static int LengthOf(Uri uri) => Math.Max(uri.OriginalString.Length, uri.AbsoluteUri.Length);

    /// <summary>Adds what has been read. Never negative.</summary>
    internal void AddRead(long bytes)
        => _read = bytes > long.MaxValue - _read ? long.MaxValue : _read + bytes;

    /// <summary>Takes <paramref name="cost"/>, which is never negative, or takes nothing and returns false.</summary>
    internal bool TryCharge(long cost)
    {
        // The limit only grows, so what is used is never more than it.
        var limit = _read > (long.MaxValue - _start) / PerByte ? long.MaxValue : _start + (PerByte * _read);
        if (cost > limit - _used)
            return false;
        _used += cost;
        return true;
    }

    /// <summary>Makes the address that <paramref name="value"/> names against <paramref name="baseUri"/>.</summary>
    /// <param name="baseUri">The base.</param>
    /// <param name="baseLength">Its <see cref="LengthOf"/>.</param>
    /// <param name="value">The text, as it is written.</param>
    /// <param name="made">The address, for <see cref="AddressResult.Made"/> only.</param>
    /// <param name="length">The <see cref="LengthOf"/> of <paramref name="made"/>.</param>
    internal AddressResult TryMake(Uri baseUri, int baseLength, string value, out Uri? made, out int length)
    {
        made = null;
        length = 0;
        if (baseLength > MaxLength || value.Length > MaxLength)
            return AddressResult.OverLimit;
        var expected = (long)baseLength + value.Length;
        if (!TryCharge(PerAddress + expected))
            return AddressResult.OverLimit;
        // Where the two together are too long, a failure can be the runtime's own length limit.
        if (!Uri.TryCreate(baseUri, value, out var result))
            return expected > MaxLength ? AddressResult.OverLimit : AddressResult.NotUri;
        var actual = LengthOf(result);
        if (actual > MaxLength || (actual > expected && !TryCharge(actual - expected)))
            return AddressResult.OverLimit;
        made = result;
        length = actual;
        return AddressResult.Made;
    }
}
