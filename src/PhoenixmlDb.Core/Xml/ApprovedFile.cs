using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using PhoenixmlDb.Core.Schema;

namespace PhoenixmlDb.Core.Xml;

/// <summary>
/// Opens a local file for <see cref="LocalFileResourceResolver"/>, if it is under an approved root.
/// </summary>
/// <remarks>
/// The path is checked before the file is opened, so that a document cannot have a file outside
/// the roots opened by naming it. The file that is open is then checked by the path the operating
/// system reports for it, before anything is read, and is read through the same stream. Nothing
/// is opened twice. Only Linux and Windows report that path here; elsewhere every file is refused.
/// </remarks>
internal static class ApprovedFile
{
    private const int MaxLinks = 40;

    /// <summary>An approved root: as the host wrote it, and with every link in it resolved.</summary>
    internal readonly record struct Root(string Configured, string Real);

    private static bool IsSupported =>
        OperatingSystem.IsWindows() || (OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid());

    /// <summary>The roots that can be used. One that cannot be resolved approves nothing.</summary>
    internal static Root[] ResolveRoots(IEnumerable<string?> configured)
    {
        var roots = new List<Root>();
        if (!IsSupported)
        {
            return [];
        }

        foreach (var path in configured)
        {
            try
            {
                if (FullPath(path) is { } full && !IsVolumeRoot(full) && RealDirectory(full) is { } real)
                {
                    roots.Add(new Root(full, real));
                }
            }
            catch (Exception ex) when (IsPathError(ex))
            {
                // Not a root that can be checked, so not one.
            }
        }

        return roots.ToArray();
    }

    /// <summary>
    /// Opens the file <paramref name="uri"/> names. Throws a fatal error when it is not approved;
    /// an I/O error from opening it is thrown as it is.
    /// </summary>
    internal static FileStream Open(Uri uri, IReadOnlyCollection<Root> roots)
    {
        var path = LexicalPath(uri);
        if (path is null || !roots.Any(r => IsUnder(path, r.Configured) || IsUnder(path, r.Real)))
        {
            throw Refused();
        }

        FileStream? stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1);
        try
        {
            // Where the file is decides, not the name it was opened by. Nothing has been read yet.
            if (!IsApproved(OpenedPath(stream), stream.CanSeek, roots))
            {
                throw Refused();
            }

            var approved = stream;
            stream = null;
            return approved;
        }
        finally
        {
            stream?.Dispose();
        }
    }

    /// <summary>
    /// Whether the open file may be read: its path is known and is below the real path of a root.
    /// A file that cannot seek is refused as well. That one can seek does not make it a regular file.
    /// </summary>
    internal static bool IsApproved(string? opened, bool canSeek, IReadOnlyCollection<Root> roots) =>
        opened is not null && canSeek && roots.Any(r => IsUnder(opened, r.Real));

    /// <summary>Whether an error is one that working with a path gives.</summary>
    internal static bool IsPathError(Exception ex) => ex is IOException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException or SecurityException;

    /// <summary>Whether <paramref name="path"/> is below <paramref name="root"/>, compared exactly.</summary>
    internal static bool IsUnder(string path, string root, char separator) =>
        path.Length > root.Length + 1
        && path.StartsWith(root, StringComparison.Ordinal)
        && path[root.Length] == separator;

    /// <summary>
    /// <paramref name="path"/> in the one form that is compared, or null when it has another form:
    /// on Linux an absolute path that is not under <c>/proc</c>, on Windows a path on a drive
    /// with no name that Windows may read as a device, a stream or another name.
    /// </summary>
    internal static string? Comparable(string? path, bool windows)
    {
        if (string.IsNullOrEmpty(path) || path.Contains('\0', StringComparison.Ordinal))
        {
            return null;
        }

        if (!windows)
        {
            return path[0] == '/' && path != "/proc" && !path.StartsWith("/proc/", StringComparison.Ordinal)
                ? path
                : null;
        }

        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\'
            || path.IndexOf(':', 2) >= 0)
        {
            return null;
        }

        foreach (var part in path[3..].Split('\\'))
        {
            if (part.Length > 0 && (part[^1] is '.' or ' ' || IsDeviceName(part)))
            {
                return null;
            }
        }

        return char.ToUpperInvariant(path[0]) + path[1..];
    }

    private static bool IsUnder(string path, string root) => IsUnder(path, root, Path.DirectorySeparatorChar);

    private static string? Comparable(string? path) => Comparable(path, OperatingSystem.IsWindows());

    private static bool IsDeviceName(string part)
    {
        var dot = part.IndexOf('.', StringComparison.Ordinal);
        var name = (dot < 0 ? part : part[..dot]).TrimEnd(' ').ToUpperInvariant();
        if (name is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$")
        {
            return true;
        }

        return name.Length == 4
            && (name.StartsWith("COM", StringComparison.Ordinal) || name.StartsWith("LPT", StringComparison.Ordinal))
            && name[3] is (>= '1' and <= '9') or '¹' or '²' or '³';
    }

    private static bool IsVolumeRoot(string path) => path.Length <= Path.GetPathRoot(path)!.Length;

    private static string? FullPath(string? path) =>
        path is not null && Path.IsPathFullyQualified(path)
            ? Comparable(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)))
            : null;

    private static string? LexicalPath(Uri uri)
    {
        if (!uri.IsAbsoluteUri || !uri.IsFile || uri.IsUnc || !string.IsNullOrEmpty(uri.Host)
            || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            return null;
        }

        try
        {
            // This exact string is checked and opened, so how the URI was decoded does not matter.
            return FullPath(uri.LocalPath);
        }
        catch (Exception ex) when (IsPathError(ex))
        {
            return null;
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "However the path of the open file cannot be had, the file is refused.")]
    private static string? OpenedPath(FileStream stream)
    {
        try
        {
            return Comparable(OpenFilePath.TryGet(stream));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The directory <paramref name="path"/> names, with every link in it resolved, or null. Each
    /// <c>..</c> in a link's target is applied to the directory it is reached in, as the
    /// operating system does on Linux, and not to the text of the path. On Windows, a link whose
    /// target has a <c>..</c> gives null.
    /// </summary>
    private static string? RealDirectory(string path)
    {
        var links = 0;
        var current = Path.GetPathRoot(path)!;
        var pending = new Stack<string>();
        Push(pending, path[current.Length..]);
        while (pending.TryPop(out var part))
        {
            if (part == ".")
            {
                continue;
            }

            if (part == "..")
            {
                current = Path.GetDirectoryName(current) ?? current;
                continue;
            }

            var next = Path.Combine(current, part);
            if (new DirectoryInfo(next).LinkTarget is not { } target)
            {
                if (!Directory.Exists(next))
                {
                    return null;
                }

                current = next;
                continue;
            }

            if (++links > MaxLinks)
            {
                return null;
            }

            // Windows applies a ".." in a link's target to the text of the target, so this walk
            // would not give the directory that Windows opens. Such a root is not used.
            if (OperatingSystem.IsWindows() && HasParentPart(target))
            {
                return null;
            }

            if (Path.IsPathRooted(target))
            {
                if (!Path.IsPathFullyQualified(target) || Comparable(target) is null)
                {
                    return null;
                }

                current = Path.GetPathRoot(target)!;
                target = target[current.Length..];
            }

            Push(pending, target);
        }

        return Comparable(current) is { } real && !IsVolumeRoot(real) && Directory.Exists(real) ? real : null;
    }

    private static bool HasParentPart(string target) =>
        Array.Exists(target.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]), static p => p == "..");

    private static void Push(Stack<string> pending, string path)
    {
        var parts = path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        for (var i = parts.Length - 1; i >= 0; i--)
        {
            pending.Push(parts[i]);
        }
    }

    private static XIncludeException Refused() =>
        new(XIncludeErrorKind.ResourceError, isFatal: true,
            "XInclude access to a local file is not allowed. A file must be in an approved folder "
            + "(LocalFileResourceResolver.AllowedRoots), on a system where that can be checked.")
        {
            HidesTarget = true,
        };
}
