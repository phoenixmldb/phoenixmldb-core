using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;

namespace PhoenixmlDb.Core.Xml;

/// <summary>
/// Default <see cref="IXmlResourceResolver"/> implementation. It reads a local file only if it is
/// under one of <see cref="AllowedRoots"/>, and an <c>http:</c> or <c>https:</c> resource only if
/// <see cref="AllowRemote"/> is set. It reads nothing else, and by default it reads nothing.
/// </summary>
/// <remarks>
/// A resource is read into memory, up to <see cref="MaxResourceBytes"/>, before it is parsed or
/// decoded. The text and nodes made from it take more memory.
/// </remarks>
public sealed class LocalFileResourceResolver : IXmlResourceResolver
{
    private static readonly TimeSpan DefaultRemoteTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Shared client for (opt-in) <c>AllowRemote</c> fetches.
    /// </summary>
    private static readonly HttpClient SharedRemoteClient = new(NewRemoteHandler())
    {
        Timeout = DefaultRemoteTimeout,
    };

    private readonly string[] _allowedRoots = [];
    private readonly Lazy<ApprovedFile.Root[]> _roots = new(static () => []);

    /// <summary>
    /// Whether <c>http:</c> and <c>https:</c> resources may be fetched. Defaults to
    /// <see langword="false"/>. It never allows a file, on this computer or on a network share.
    /// </summary>
    /// <remarks>
    /// Any address can then be fetched, also one on a private network or on this computer.
    /// Redirects are not followed. Cookies are not kept or sent, so a resource that needs them
    /// cannot be included. The request and its whole response are given 30 seconds, but
    /// looking up the host's name may take longer than that.
    /// </remarks>
    public bool AllowRemote { get; init; }

    /// <summary>
    /// The folders that local files may be read from, with everything below them, as full paths.
    /// None by default, and then no local file is read.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A file is opened only if its path is under a root. It is read only if the file that is
    /// then open is under a root too, with every link resolved. That can be checked on Linux
    /// (but not Android) and Windows; on other systems, and where it cannot be checked, every file
    /// is refused. Write each root with its exact upper- and lower-case letters, and on Windows
    /// with its long names, on a drive letter. A root that cannot be resolved, or that is a
    /// whole volume, approves nothing.
    /// </para>
    /// <para>
    /// <b>Only people you trust may be able to change what is in a root</b>, or replace the root
    /// or a folder above it. The roots are resolved once, at the first use. Someone who can write
    /// in a root can put a hard link there to a file outside it, which is then read. They can also
    /// put a link or a special file there: opening it may wait or have another effect, before it
    /// can be refused, and a special file that can be read like an ordinary one may be read up to
    /// the limit. Mounted folders and mapped drives under a root are part of it.
    /// </para>
    /// </remarks>
    public IReadOnlyList<string> AllowedRoots
    {
        get => _allowedRoots;
        init
        {
            var roots = value?.ToArray() ?? [];
            _allowedRoots = roots;
            _roots = new Lazy<ApprovedFile.Root[]>(() => ApprovedFile.ResolveRoots(roots));
        }
    }

    /// <summary>
    /// Maximum size of a single resolved resource, in bytes (and for XML also in characters).
    /// Default 64 MiB; <c>&lt;= 0</c> = unlimited. An oversized resource surfaces as a resource
    /// error (fallback-eligible). In <see cref="XIncludeProcessor.Expand"/>, the lower limit of
    /// this one and <see cref="XIncludeOptions.MaxResourceBytes"/> applies, where both are set.
    /// </summary>
    public long MaxResourceBytes { get; init; } = 64L * 1024 * 1024;

    /// <summary>For tests of remote fetches without a network.</summary>
    internal HttpClient RemoteClient { get; init; } = SharedRemoteClient;

    /// <summary>For tests: how long one remote request and its whole response may take.</summary>
    internal TimeSpan RemoteTimeout { get; init; } = DefaultRemoteTimeout;

    /// <inheritdoc />
    public XmlReader ResolveXml(Uri absolute) => ResolveXml(absolute, MaxResourceBytes, limiter: null);

    /// <summary><see cref="ResolveXml(Uri)"/> within one expansion, whose limits also apply.</summary>
    internal XmlReader ResolveXml(Uri absolute, long maxBytes, XIncludeLimiter? limiter)
    {
        if (!absolute.IsAbsoluteUri)
        {
            throw new XIncludeException(isFatal: true, $"XInclude resource URI must be absolute: '{absolute}'.");
        }

        var isFile = absolute.IsFile;
        var bytes = isFile
            ? ReadFile(absolute, maxBytes, limiter)
            : ReadRemote(absolute, accept: null, acceptLanguage: null, maxBytes, limiter, out _);

        // Secure settings for the sub-parse: no DTD processing (blocks XXE / billion-laughs)
        // and no further external-entity/URI resolution. Whitespace is preserved by default
        // (IgnoreWhitespace = false) so included content round-trips faithfully. The reader gets
        // only the bytes already read; it must not itself dereference anything.
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreWhitespace = false,
            CloseInput = true,
        };
        if (maxBytes > 0)
        {
            settings.MaxCharactersInDocument = maxBytes;
        }

        var content = new MemoryStream(bytes, writable: false);
        return isFile
            ? XmlReader.Create(content, settings)
            : XmlReader.Create(content, settings, absolute.AbsoluteUri);
    }

    /// <inheritdoc />
    public string ResolveText(Uri absolute, string? encoding, string? accept, string? acceptLanguage) =>
        ResolveText(absolute, encoding, accept, acceptLanguage, MaxResourceBytes, limiter: null);

    /// <summary>
    /// <see cref="ResolveText(Uri, string?, string?, string?)"/> within one expansion, whose
    /// limits also apply.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Any failure fetching the text resource must be surfaced as a non-fatal " +
            "XIncludeException so ProcessInclude can route it through fallback recovery.")]
    internal string ResolveText(Uri absolute, string? encoding, string? accept, string? acceptLanguage,
        long maxBytes, XIncludeLimiter? limiter)
    {
        if (!absolute.IsAbsoluteUri)
        {
            // A non-absolute URI is a caller error, not a fetch failure — fatal (not
            // fallback-eligible), matching ResolveXml.
            throw new XIncludeException(XIncludeErrorKind.ResourceError, isFatal: true,
                $"XInclude resource URI must be absolute: '{absolute}'.");
        }

        // Access is checked first, and only then the encoding. So a resource that may not be used
        // is refused, whatever its encoding is. A local error does not give the address.
        Encoding? enc;
        byte[] bytes;
        string? charset = null;
        if (absolute.IsFile)
        {
            using var stream = OpenFile(absolute);
            enc = TextEncoding(encoding, hidesTarget: true);
            bytes = ReadOpened(stream, maxBytes, limiter);
        }
        else
        {
            CheckRemoteAllowed(absolute);
            enc = TextEncoding(encoding, hidesTarget: false);
            try
            {
                bytes = ReadRemote(absolute, accept, acceptLanguage, maxBytes, limiter, out charset);
            }
            catch (XIncludeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new XIncludeException(XIncludeErrorKind.ResourceError, isFatal: false,
                    $"Could not fetch text resource '{absolute}': {ex.Message}", ex);
            }
        }

        // Explicit encoding wins; else the response's charset; else detect BOM; else UTF-8.
        if (enc is null && !string.IsNullOrEmpty(charset))
        {
            try
            {
                enc = Encoding.GetEncoding(charset);
            }
            catch (ArgumentException)
            {
                // fall through to BOM/UTF-8
            }
        }

        return enc is null ? DecodeWithBomOrUtf8(bytes) : enc.GetString(StripBom(bytes, enc));
    }

    /// <summary>
    /// How the shared client fetches. Auto-redirect is disabled, so a response cannot send an
    /// allowed fetch on to another address. Cookies are not kept: the client is shared, and one
    /// request's cookies must not go with another's.
    /// </summary>
    internal static SocketsHttpHandler NewRemoteHandler() => new() { AllowAutoRedirect = false, UseCookies = false };

    /// <summary>
    /// The encoding that a parse="text" include names, or <see langword="null"/> when it names
    /// none. A name that is not known is a resource error that is not fatal. For a local file,
    /// the error is marked so that the address of the file is not given with it.
    /// </summary>
    private static Encoding? TextEncoding(string? encoding, bool hidesTarget)
    {
        if (string.IsNullOrEmpty(encoding))
        {
            return null;
        }

        try
        {
            return Encoding.GetEncoding(encoding);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            throw new XIncludeException(XIncludeErrorKind.ResourceError, isFatal: false,
                $"Unknown parse=text encoding '{encoding}'.", ex)
            {
                HidesTarget = hidesTarget,
            };
        }
    }

    private byte[] ReadFile(Uri absolute, long maxBytes, XIncludeLimiter? limiter)
    {
        using var stream = OpenFile(absolute);
        return ReadOpened(stream, maxBytes, limiter);
    }

    private FileStream OpenFile(Uri absolute)
    {
        try
        {
            return ApprovedFile.Open(absolute, _roots.Value);
        }
        catch (Exception ex) when (ApprovedFile.IsPathError(ex))
        {
            throw LocalReadError();
        }
    }

    private static byte[] ReadOpened(FileStream stream, long maxBytes, XIncludeLimiter? limiter)
    {
        try
        {
            return ReadLimitedAsync(buffer => new ValueTask<int>(stream.Read(buffer.Span)), maxBytes, limiter)
                .AsTask().GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ApprovedFile.IsPathError(ex))
        {
            throw LocalReadError();
        }
    }

    // No inner exception: its message can have the path.
    private static XIncludeException LocalReadError() =>
        new(XIncludeErrorKind.ResourceError, isFatal: false, "XInclude could not read a local file.")
        {
            HidesTarget = true,
        };

    private void CheckRemoteAllowed(Uri absolute)
    {
        if (!AllowRemote || (absolute.Scheme != Uri.UriSchemeHttp && absolute.Scheme != Uri.UriSchemeHttps))
        {
            throw new XIncludeException(XIncludeErrorKind.ResourceError, isFatal: true,
                "XInclude access to a remote resource is not allowed. Only http: and https: "
                + "resources can be fetched, and only when AllowRemote is true.")
            {
                HidesTarget = true,
            };
        }
    }

    private byte[] ReadRemote(Uri absolute, string? accept, string? acceptLanguage, long maxBytes,
        XIncludeLimiter? limiter, out string? charset)
    {
        CheckRemoteAllowed(absolute);

        // One deadline for the request and for reading the whole response. The response is not
        // buffered first, so that the limit applies while it is read: a Content-Length can be
        // missing or wrong.
        using var deadline = new CancellationTokenSource(RemoteTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, absolute);
        if (!string.IsNullOrEmpty(accept))
        {
            request.Headers.TryAddWithoutValidation("Accept", accept);
        }

        if (!string.IsNullOrEmpty(acceptLanguage))
        {
            request.Headers.TryAddWithoutValidation("Accept-Language", acceptLanguage);
        }

        using var response = RemoteClient.Send(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        response.EnsureSuccessStatusCode();
        charset = response.Content.Headers.ContentType?.CharSet;
        using var stream = response.Content.ReadAsStream(deadline.Token);
        return ReadLimitedAsync(buffer => stream.ReadAsync(buffer, deadline.Token), maxBytes, limiter)
            .AsTask().GetAwaiter().GetResult();
    }

    /// <summary>
    /// Reads to the end, or until a limit is passed. It never asks for more than one byte over
    /// what is left, and relies on nothing but the bytes it gets. Every byte read counts towards
    /// the total of the expansion, also when the resource is then refused.
    /// </summary>
    internal static async ValueTask<byte[]> ReadLimitedAsync(Func<Memory<byte>, ValueTask<int>> read,
        long maxBytes, XIncludeLimiter? limiter)
    {
        using var content = new MemoryStream();
        var chunk = new byte[81920];
        while (true)
        {
            var left = Math.Min(
                maxBytes > 0 ? maxBytes - content.Length : long.MaxValue,
                limiter?.ResourceBytesLeft ?? long.MaxValue);
            var size = (int)Math.Min(chunk.Length - 1, left) + 1;
            var count = await read(chunk.AsMemory(0, size)).ConfigureAwait(false);
            if (count == 0)
            {
                return content.ToArray();
            }

            // The total first: passing it is fatal, and passing both must be too.
            limiter?.ConsumeResourceBytes(count);
            if (maxBytes > 0 && content.Length + count > maxBytes)
            {
                throw new XIncludeException(XIncludeErrorKind.ResourceError, isFatal: false,
                    $"An XInclude resource is larger than MaxResourceBytes ({maxBytes}).");
            }

            await content.WriteAsync(chunk.AsMemory(0, count)).ConfigureAwait(false);
        }
    }

    private static byte[] StripBom(byte[] bytes, Encoding enc)
    {
        var preamble = enc.GetPreamble();
        if (preamble.Length > 0 && bytes.Length >= preamble.Length)
        {
            for (var i = 0; i < preamble.Length; i++)
            {
                if (bytes[i] != preamble[i])
                {
                    return bytes;
                }
            }

            return bytes[preamble.Length..];
        }

        return bytes;
    }

    private static string DecodeWithBomOrUtf8(byte[] bytes)
    {
        // BOM detection (UTF-8, UTF-32, UTF-16); default UTF-8 (no BOM). UTF-32 is tested
        // BEFORE UTF-16 because a UTF-32LE BOM (FF FE 00 00) starts with the UTF-16LE BOM
        // bytes (FF FE) and would otherwise be mis-detected as UTF-16LE.
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0x00 && bytes[3] == 0x00)
        {
            return new UTF32Encoding(bigEndian: false, byteOrderMark: false).GetString(bytes, 4, bytes.Length - 4);
        }

        if (bytes.Length >= 4 && bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0xFE && bytes[3] == 0xFF)
        {
            return new UTF32Encoding(bigEndian: true, byteOrderMark: false).GetString(bytes, 4, bytes.Length - 4);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        return Encoding.UTF8.GetString(bytes);
    }
}
