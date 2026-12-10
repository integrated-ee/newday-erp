using System.Text;

namespace Overlay.Fields;

/// <summary>
/// Tenant-defined text patterns. JSON Schema <c>pattern</c> is ECMA-262, and the same pattern
/// runs in the browser and partner plugins (Ajv compiles with the <c>u</c> flag) and in the
/// kernel (.NET), which differ on everyday syntax: .NET <c>$</c> also matches before a final
/// newline, <c>\d</c> and <c>\w</c> match any Unicode digit or letter, <c>.</c> matches <c>\r</c>,
/// and .NET counts UTF-16 units where JavaScript with <c>u</c> counts code points.
/// So tenants may only use a subset that compiles in both and reads the same, and the kernel runs
/// a translation of it:
/// <list type="bullet">
/// <item><c>$</c> becomes <c>\z</c>;</item>
/// <item><c>.</c> and negated classes match a surrogate pair as one character, and never a lone surrogate unit;</item>
/// <item>refused: escapes other than syntax characters (write <c>[0-9]</c>, not <c>\d</c>),
/// groups starting with <c>(?</c> other than <c>(?:</c>, bare <c>]</c>, <c>}</c> or a <c>{</c>
/// that is not a quantifier, <c>[</c> inside a class (.NET class subtraction), and characters
/// outside the Basic Multilingual Plane in the pattern itself.</item>
/// </list>
/// </summary>
public static class SafePattern
{
    // ECMA-262 SyntaxCharacter plus '/': the only identity escapes allowed with the u flag outside a class.
    private const string SyntaxCharacters = "^$\\.*+?()[]{}|/";

    private const string Pair = @"[\uD800-\uDBFF][\uDC00-\uDFFF]";
    private const string Dot = @"(?:" + Pair + @"|[^\n\r  \uD800-\uDFFF])";

    public static bool TryTranslate(string pattern, out string dotnet, out string error)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        var sb = new StringBuilder(pattern.Length + 16);
        dotnet = "";
        error = "";
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (char.IsSurrogate(c)) return Fail("characters outside the Basic Multilingual Plane are not allowed", out error);
            switch (c)
            {
                case '\\':
                    if (i + 1 >= pattern.Length || !SyntaxCharacters.Contains(pattern[i + 1], StringComparison.Ordinal))
                        return Fail(@"only syntax characters can be escaped (^ $ \ . * + ? ( ) [ ] { } | /); use [0-9] instead of \d", out error);
                    sb.Append('\\').Append(pattern[++i]);
                    break;
                case '[':
                    if (!TryClass(pattern, ref i, sb, out error)) return false;
                    break;
                case ']' or '}':
                    return Fail($"a bare '{c}' is not allowed; escape it", out error);
                case '{':
                    if (!TryQuantifier(pattern, ref i, sb)) return Fail("'{' must start a quantifier {n}, {n,} or {n,m}; escape it otherwise", out error);
                    break;
                case '$':
                    sb.Append(@"\z");
                    break;
                case '.':
                    sb.Append(Dot);
                    break;
                case '(' when i + 1 < pattern.Length && pattern[i + 1] == '?':
                    if (i + 2 < pattern.Length && pattern[i + 2] == ':')
                    {
                        sb.Append("(?:");
                        i += 2;
                        break;
                    }
                    return Fail("lookarounds and named groups are not allowed; (?: ... ) is", out error);
                default:
                    sb.Append(c);
                    break;
            }
        }
        dotnet = sb.ToString();
        return true;
    }

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }

    // [ ... ] starting at pattern[i]. Inside a class, '-' may be escaped too; '[' is refused.
    private static bool TryClass(string pattern, ref int i, StringBuilder sb, out string error)
    {
        var start = i;
        var negated = i + 1 < pattern.Length && pattern[i + 1] == '^';
        var body = new StringBuilder();
        i += negated ? 2 : 1;
        for (; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (char.IsSurrogate(c)) return Fail("characters outside the Basic Multilingual Plane are not allowed", out error);
            if (c == ']')
            {
                if (body.Length == 0) return Fail("empty character class", out error);
                // A negated class matches an astral character as one character, as JavaScript does.
                sb.Append(negated
                    ? $"(?:{Pair}|[^{body}\\uD800-\\uDFFF])"
                    : $"[{body}]");
                error = "";
                return true;
            }
            if (c == '[') return Fail("'[' inside a class is not allowed (.NET reads it as class subtraction); escape it", out error);
            if (c == '\\')
            {
                if (i + 1 >= pattern.Length || !(SyntaxCharacters + "-").Contains(pattern[i + 1], StringComparison.Ordinal))
                    return Fail(@"only syntax characters and '-' can be escaped in a class; use 0-9 instead of \d", out error);
                body.Append('\\').Append(pattern[++i]);
                continue;
            }
            // A '-' first or last in the class is a literal in both dialects. Escape it, so that
            // appending the surrogate range cannot turn it into a range ("[^a-" + "\uD800-...").
            if (c == '-' && (body.Length == 0 || (i + 1 < pattern.Length && pattern[i + 1] == ']')))
            {
                body.Append(@"\-");
                continue;
            }
            body.Append(c);
        }
        i = start;
        return Fail("unclosed character class", out error);
    }

    // {n}, {n,} or {n,m} starting at pattern[i].
    private static bool TryQuantifier(string pattern, ref int i, StringBuilder sb)
    {
        var close = pattern.IndexOf('}', i);
        if (close < 0) return false;
        var inner = pattern.AsSpan(i + 1, close - i - 1);
        var comma = inner.IndexOf(',');
        var min = comma < 0 ? inner : inner[..comma];
        var max = comma < 0 ? ReadOnlySpan<char>.Empty : inner[(comma + 1)..];
        static bool Digits(ReadOnlySpan<char> s) => s.Length is > 0 and <= 4 && !s.ContainsAnyExceptInRange('0', '9');
        if (!Digits(min) || (comma >= 0 && max.Length > 0 && !Digits(max))) return false;
        // Nothing to quantify: start of pattern, or right after an unescaped '(', '|' or '^'.
        if (i == 0 || (pattern[i - 1] is '(' or '|' or '^' && !(i >= 2 && pattern[i - 2] == '\\'))) return false;
        sb.Append(pattern, i, close - i + 1);
        i = close;
        return true;
    }
}
