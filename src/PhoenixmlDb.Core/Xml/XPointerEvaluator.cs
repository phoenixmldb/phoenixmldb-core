using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.XPath;

namespace PhoenixmlDb.Core.Xml;

/// <summary>
/// Resolves an XInclude <c>xpointer</c>/<c>fragid</c> value against a target
/// <see cref="XmlDocument"/>, per the W3C XPointer Framework: shorthand (barename),
/// <c>element()</c>, <c>xmlns()</c>, and <c>xpath1()</c> schemes. <c>xpath1()</c> uses
/// System.Xml's built-in XPath 1.0 engine. Returns the selected nodes in document order
/// (empty if nothing is selected); throws a fatal <see cref="XIncludeException"/> for a
/// grammar-invalid pointer or an invalid <c>xpath1()</c> expression. An <c>element()</c> part
/// whose data is not valid selects nothing, and the next part is tried.
/// </summary>
internal static class XPointerEvaluator
{
    private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";

    public static IReadOnlyList<XmlNode> Evaluate(XmlDocument target, string pointer, int xpathTimeoutMs)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(pointer);

        // Shorthand: a bare NCName with no scheme part.
        if (IsShorthand(pointer))
        {
            return SelectByXmlId(target, pointer);
        }

        var nsmgr = new XmlNamespaceManager(target.NameTable);
        nsmgr.AddNamespace("xml", XmlNamespace);

        foreach (var (scheme, data) in ParseParts(pointer))
        {
            switch (scheme)
            {
                case "xmlns":
                    BindXmlns(nsmgr, data);
                    break;
                case "element":
                    var el = EvaluateElement(target, data);
                    if (el.Count > 0) return el;
                    break;
                case "xpath1":
                    var xp = EvaluateXPath1(target, data, nsmgr, xpathTimeoutMs);
                    if (xp.Count > 0) return xp;
                    break;
                default:
                    // Unknown scheme part is ignored per the XPointer Framework; try the next.
                    break;
            }
        }

        return Array.Empty<XmlNode>();
    }

    // A shorthand is an NCName: a letter or '_' followed by NCName chars, no '(' anywhere.
    private static bool IsShorthand(string pointer)
    {
        if (pointer.Length == 0 || pointer.Contains('(', StringComparison.Ordinal)) return false;
        if (!(char.IsLetter(pointer[0]) || pointer[0] == '_')) return false;
        foreach (var c in pointer)
        {
            if (!(char.IsLetterOrDigit(c) || c is '_' or '-' or '.')) return false;
        }
        return true;
    }

    private static IReadOnlyList<XmlNode> SelectByXmlId(XmlDocument target, string id)
    {
        var nsmgr = new XmlNamespaceManager(target.NameTable);
        nsmgr.AddNamespace("xml", XmlNamespace);
        // Both callers check the id first: a shorthand pointer with IsShorthand, and the name in
        // an element() part with IsNCName. Neither accepts a quote, so the id stays inside the
        // single-quoted literal. If the expression is not valid all the same, that is a malformed
        // pointer (fatal), and the raw XPathException does not escape the evaluator's contract.
        try
        {
            return ToList(target.SelectNodes($"//*[@xml:id='{id}']", nsmgr));
        }
        catch (XPathException ex)
        {
            throw new XIncludeException(XIncludeErrorKind.MalformedInclude, isFatal: true,
                $"xpointer id '{id}' is not a valid NCName.", ex);
        }
    }

    // Parse "scheme(data) scheme(data) ..." honoring the Framework escaping in data:
    // '^(' , '^)' are literal parens; '^^' is a literal '^'; balanced unescaped parens are kept.
    private static List<(string Scheme, string Data)> ParseParts(string pointer)
    {
        var parts = new List<(string, string)>();
        int i = 0, n = pointer.Length;
        while (i < n)
        {
            // Skip inter-part whitespace.
            while (i < n && char.IsWhiteSpace(pointer[i])) i++;
            if (i >= n) break;

            // Scheme name: up to '('.
            int schemeStart = i;
            while (i < n && pointer[i] != '(') i++;
            if (i >= n) throw Malformed($"xpointer part is missing '(': '{pointer}'.");
            var scheme = pointer[schemeStart..i].Trim();
            if (scheme.Length == 0) throw Malformed($"xpointer part has empty scheme: '{pointer}'.");

            // Data: from after '(' to the matching ')', tracking nested balanced parens and
            // the '^(' '^)' '^^' escapes.
            i++; // consume '('
            var sb = new StringBuilder();
            int depth = 1;
            while (i < n)
            {
                var c = pointer[i];
                if (c == '^' && i + 1 < n && pointer[i + 1] is '(' or ')' or '^')
                {
                    sb.Append(pointer[i + 1]);
                    i += 2;
                    continue;
                }
                if (c == '(') { depth++; sb.Append(c); i++; continue; }
                if (c == ')')
                {
                    depth--;
                    if (depth == 0) { i++; break; }
                    sb.Append(c); i++; continue;
                }
                sb.Append(c); i++;
            }
            if (depth != 0) throw Malformed($"xpointer part has unbalanced parentheses: '{pointer}'.");
            parts.Add((scheme, sb.ToString()));
        }
        if (parts.Count == 0) throw Malformed($"xpointer is not a valid pointer: '{pointer}'.");
        return parts;
    }

    private const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";

    /// <summary>
    /// XPointer xmlns() scheme: <c>NCName S? '=' S? EscapedNamespaceName</c>, where S is a space,
    /// tab, CR or LF. A part that does not have this form, or that would bind the prefix
    /// <c>xml</c> or <c>xmlns</c> or the namespace of either, is ignored: it is not an error and
    /// changes nothing. A later part for the same prefix replaces the earlier binding. The
    /// namespace name can be empty, and its last character is kept as it is.
    /// </summary>
    private static void BindXmlns(XmlNamespaceManager nsmgr, string data)
    {
        int eq = data.IndexOf('=', StringComparison.Ordinal);
        if (eq < 0) return;

        int end = eq;
        while (end > 0 && IsXPointerSpace(data[end - 1])) end--;
        var prefix = data[..end];

        int start = eq + 1;
        while (start < data.Length && IsXPointerSpace(data[start])) start++;
        var uri = data[start..];

        if (!IsNCName(prefix)) return;
        if (string.Equals(prefix, "xml", StringComparison.Ordinal)
            || string.Equals(prefix, "xmlns", StringComparison.Ordinal)
            || string.Equals(uri, XmlNamespace, StringComparison.Ordinal)
            || string.Equals(uri, XmlnsNamespace, StringComparison.Ordinal))
        {
            return;
        }

        nsmgr.AddNamespace(prefix, uri);
    }

    // S in XML 1.0: space, tab, CR or LF.
    private static bool IsXPointerSpace(char c) => c is ' ' or '\t' or '\r' or '\n';

    private static IReadOnlyList<XmlNode> EvaluateElement(XmlDocument target, string data)
    {
        // Without a name, the first step is empty and the document is the starting point.
        var steps = data.Split('/');
        if (!IsElementData(steps))
        {
            // XPointer element() scheme, section 3: such a part identifies nothing. It is not an
            // error, and the next part is tried.
            return Array.Empty<XmlNode>();
        }

        XmlNode current = target;
        if (steps[0].Length > 0)
        {
            var idMatches = SelectByXmlId(target, steps[0]);
            if (idMatches.Count == 0) return Array.Empty<XmlNode>();
            current = idMatches[0];
        }

        for (int s = 1; s < steps.Length; s++)
        {
            // The step is a valid number, so this fails only where it is too large for an int.
            // No element has that many children.
            if (!int.TryParse(steps[s], NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                || NthElementChild(current, index) is not { } child)
            {
                return Array.Empty<XmlNode>();
            }
            current = child;
        }

        return current is XmlElement ? new List<XmlNode> { current } : Array.Empty<XmlNode>();
    }

    /// <summary>
    /// Whether the data of an element() part, divided at each '/', is valid:
    /// <c>( NCName ChildSequence? ) | ChildSequence</c>, where ChildSequence is
    /// <c>('/' [1-9] [0-9]*)+</c>. All of it is checked before anything is looked up.
    /// </summary>
    private static bool IsElementData(string[] steps)
    {
        var name = steps[0];
        if (name.Length == 0 ? steps.Length == 1 : !IsNCName(name)) return false;
        for (int s = 1; s < steps.Length; s++)
        {
            if (!IsChildNumber(steps[s])) return false;
        }
        return true;
    }

    // [1-9] [0-9]*, in ASCII digits only: no sign, white space or leading zero.
    private static bool IsChildNumber(string step)
    {
        if (step.Length == 0 || step[0] == '0') return false;
        foreach (var c in step)
        {
            if (!char.IsAsciiDigit(c)) return false;
        }
        return true;
    }

    /// <summary>
    /// Whether <paramref name="text"/> is an NCName: a Name of XML 1.0 (Fifth Edition) without a
    /// colon. Every NCName of the earlier editions is one too. The ranges are written here, so the
    /// answer does not depend on the Unicode data of the runtime.
    /// </summary>
    private static bool IsNCName(string text)
    {
        var rest = text.AsSpan();
        var first = true;
        while (!rest.IsEmpty)
        {
            // Half of a surrogate pair decodes as U+FFFD, which a name can have, so it is refused
            // by the status and not by the value.
            if (Rune.DecodeFromUtf16(rest, out var rune, out var length) != OperationStatus.Done) return false;
            if (!IsNameStart(rune.Value) && (first || !IsOtherNameChar(rune.Value))) return false;
            first = false;
            rest = rest[length..];
        }
        return !first;
    }

    // NameStartChar, without ':'.
    private static bool IsNameStart(int c) => c
        is (>= 'A' and <= 'Z') or '_' or (>= 'a' and <= 'z')
        or (>= 0xC0 and <= 0xD6) or (>= 0xD8 and <= 0xF6) or (>= 0xF8 and <= 0x2FF)
        or (>= 0x370 and <= 0x37D) or (>= 0x37F and <= 0x1FFF) or (>= 0x200C and <= 0x200D)
        or (>= 0x2070 and <= 0x218F) or (>= 0x2C00 and <= 0x2FEF) or (>= 0x3001 and <= 0xD7FF)
        or (>= 0xF900 and <= 0xFDCF) or (>= 0xFDF0 and <= 0xFFFD) or (>= 0x10000 and <= 0xEFFFF);

    // What NameChar has and NameStartChar does not.
    private static bool IsOtherNameChar(int c) => c
        is '-' or '.' or (>= '0' and <= '9') or 0xB7
        or (>= 0x300 and <= 0x36F) or (>= 0x203F and <= 0x2040);

    private static XmlElement? NthElementChild(XmlNode parent, int oneBasedIndex)
    {
        int count = 0;
        foreach (XmlNode child in parent.ChildNodes)
        {
            if (child is XmlElement e)
            {
                count++;
                if (count == oneBasedIndex) return e;
            }
        }
        return null;
    }

    private static IReadOnlyList<XmlNode> EvaluateXPath1(
        XmlDocument target, string data, XmlNamespaceManager nsmgr, int xpathTimeoutMs)
    {
        try
        {
            if (xpathTimeoutMs <= 0)
            {
                // Unlimited: evaluate inline. The whole expansion already runs on the large-stack
                // worker thread (see XIncludeProcessor.Expand), so a deeply nested target cannot
                // overflow the (uncatchable) host stack here.
                return ToList(target.SelectNodes(data, nsmgr));
            }

            // Bounded: hand off to a large-stack worker with a join timeout — NOT the ThreadPool,
            // whose ~1 MB stack a deeply nested target could StackOverflow (uncatchable → host
            // crash), and whose pooled threads an abandoned uncancellable evaluation would starve.
            // A fatal XPath expression is rethrown as XPathException (original stack preserved) and
            // classified below; a timeout raises LimitExceeded from inside the runner.
            return XIncludeProcessor.RunOnLargeStack(
                () => ToList(target.SelectNodes(data, nsmgr)),
                "XInclude-xpath1",
                xpathTimeoutMs,
                $"xpath1() evaluation exceeded {xpathTimeoutMs} ms.");
        }
        catch (XPathException ex)
        {
            throw new XIncludeException(XIncludeErrorKind.MalformedInclude, isFatal: true,
                $"xpath1() expression is not valid XPath: '{data}'.", ex);
        }
    }

    private static IReadOnlyList<XmlNode> ToList(XmlNodeList? nodes)
    {
        if (nodes is null || nodes.Count == 0) return Array.Empty<XmlNode>();
        var list = new List<XmlNode>(nodes.Count);
        foreach (XmlNode node in nodes) list.Add(node);
        return list;
    }

    private static XIncludeException Malformed(string message)
        => new(XIncludeErrorKind.MalformedInclude, isFatal: true, message);
}
