using System.Globalization;
using System.Text;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Diagnostics.Obd;

namespace RbgCanInsight.Analysis.Query;

/// <summary>
/// Diagnostic query language over <see cref="DiagnosticConversationRow"/>. Terms: <c>svc=22</c>, <c>sub=03</c>,
/// <c>did=F190|F18C</c>, <c>rid=FF00</c>, <c>nrc=31|78</c>, <c>dtc=P0420|0x123456</c>, <c>ecu=Name|0x7E0</c>,
/// <c>kind=request|response|negative|pending|positive|noresponse|suppressed|malformed|orphan</c>, <c>dur&gt;50ms</c>,
/// <c>t:1.5..3</c> or <c>t&gt;=2</c> (seconds from the origin), <c>cert=confirmed|probable|hypothetical</c> (also
/// <c>cert&gt;=probable</c>), <c>proto=uds|obd|j1939|kwp</c> and <c>text~"substring"</c>. Numbers are hexadecimal for
/// svc/sub/did/rid/nrc (an optional <c>0x</c> is accepted) and names from the standards or loaded catalogs work too.
/// Combinators follow <see cref="FrameQuery"/>: space means AND, standalone <c>OR</c> or <c>|</c> means OR, a leading
/// <c>-</c> or <c>NOT</c> negates, <c>|</c> inside a term lists alternatives; additionally <c>AND</c>, <c>&amp;&amp;</c>,
/// <c>||</c>, <c>!</c> and parentheses. Values with spaces are written in double quotes (<c>\"</c> and <c>\\</c> escape).
/// </summary>
public sealed class DiagnosticQuery
{
    public static readonly IReadOnlyList<string> Keys =
        ["svc", "sub", "did", "rid", "nrc", "dtc", "ecu", "kind", "dur", "t", "cert", "proto", "text"];

    public static readonly IReadOnlyList<string> KindValues =
        ["request", "response", "negative", "pending", "positive", "noresponse", "suppressed", "malformed", "orphan"];

    private readonly Node _root;

    internal DiagnosticQuery(string text, Node root) { Text = text; _root = root; }

    public string Text { get; }

    public bool Matches(DiagnosticConversationRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return _root.Eval(new Facts(row));
    }

    /// <summary>Rows that match, in their original order.</summary>
    public IReadOnlyList<DiagnosticConversationRow> Filter(IReadOnlyList<DiagnosticConversationRow> rows, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var result = new List<DiagnosticConversationRow>();
        for (var i = 0; i < rows.Count; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (Matches(rows[i])) result.Add(rows[i]);
        }
        return result;
    }

    /// <summary>Frame adapter: the indices of every frame of every matching conversation, so the Trace grid can show
    /// exactly the frames that belong to the matched conversations.</summary>
    public IReadOnlySet<int> MatchingFrameIndices(IReadOnlyList<DiagnosticConversationRow> rows, CancellationToken cancellationToken = default)
    {
        var set = new HashSet<int>();
        foreach (var row in Filter(rows, cancellationToken))
            foreach (var index in row.Conversation.FrameIndices)
                if (index >= 0) set.Add(index);
        return set;
    }

    /// <summary>True when the text uses a key that only this language knows (svc, sub, did, rid, nrc, dtc, ecu, kind, dur,
    /// cert, proto, text), so a host can route it here instead of to the frame filter.</summary>
    public static bool LooksDiagnostic(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var token in Tokenize(text, out _))
        {
            if (token.Kind != TokenKind.Term) continue;
            var t = token.Text.TrimStart('-', '!');
            var split = KeyEnd(t);
            if (split > 0 && Keys.Contains(t[..split].ToLowerInvariant()) && t[..split].ToLowerInvariant() is not "t") return true;
        }
        return false;
    }

    private const int MaxTokens = 2000;

    public static DiagnosticQueryParseResult Parse(string? text, DiagnosticQueryOptions? options = null)
    {
        options ??= new DiagnosticQueryOptions();
        text ??= "";
        var errors = new List<DiagnosticQueryError>();
        var tokens = Tokenize(text, out var tokenizeErrors);
        errors.AddRange(tokenizeErrors);
        // The condition tree is evaluated recursively; an absurdly long query would overflow the stack.
        if (tokens.Count > MaxTokens)
        {
            errors.Add(new DiagnosticQueryError(0, Math.Min(text.Length, 1), $"The query has more than {MaxTokens} terms.", []));
            return new DiagnosticQueryParseResult(null, errors);
        }
        var parser = new Parser(tokens, text, new Names(options), options, errors);
        var root = parser.ParseAll();
        if (errors.Count > 0) return new DiagnosticQueryParseResult(null, errors);
        return new DiagnosticQueryParseResult(new DiagnosticQuery(text, root ?? Node.True), []);
    }

    // ------------------------------------------------------------------------------------------ tokens

    private enum TokenKind { Term, And, Or, Not, Open, Close }

    private readonly record struct Token(TokenKind Kind, string Text, int Position, int Length, bool Quoted = false);

    private static int KeyEnd(string term)
    {
        var i = 0;
        while (i < term.Length && char.IsAsciiLetter(term[i])) i++;
        return i < term.Length && term[i] is '=' or ':' or '<' or '>' or '!' or '~' ? i : -1;
    }

    private static List<Token> Tokenize(string text, out List<DiagnosticQueryError> errors)
    {
        errors = [];
        var tokens = new List<Token>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '(') { tokens.Add(new Token(TokenKind.Open, "(", i, 1)); i++; continue; }
            if (c == ')') { tokens.Add(new Token(TokenKind.Close, ")", i, 1)); i++; continue; }
            var start = i;
            var sb = new StringBuilder();
            var quoted = false;
            while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] != '(' && text[i] != ')')
            {
                if (text[i] == '"')
                {
                    quoted = true;
                    var open = i++;
                    var closed = false;
                    while (i < text.Length)
                    {
                        if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] is '"' or '\\') { sb.Append(text[i + 1]); i += 2; continue; }
                        if (text[i] == '"') { closed = true; i++; break; }
                        sb.Append(text[i++]);
                    }
                    if (!closed) errors.Add(new DiagnosticQueryError(open, text.Length - open, "The quoted text is not closed.", ["add a closing \""]));
                }
                else sb.Append(text[i++]);
            }
            var word = sb.ToString();
            var length = i - start;
            if (!quoted && word.Equals("AND", StringComparison.OrdinalIgnoreCase) || word == "&&") tokens.Add(new Token(TokenKind.And, word, start, length));
            else if (!quoted && (word.Equals("OR", StringComparison.OrdinalIgnoreCase) || word is "|" or "||")) tokens.Add(new Token(TokenKind.Or, word, start, length));
            else if (!quoted && (word.Equals("NOT", StringComparison.OrdinalIgnoreCase) || word == "!")) tokens.Add(new Token(TokenKind.Not, word, start, length));
            else tokens.Add(new Token(TokenKind.Term, word, start, length, quoted));
        }
        return tokens;
    }

    // ------------------------------------------------------------------------------------------ parser

    private sealed class Parser(List<Token> tokens, string text, Names names, DiagnosticQueryOptions options, List<DiagnosticQueryError> errors)
    {
        private int _i;
        private int _depth;

        private Token? Peek => _i < tokens.Count ? tokens[_i] : null;

        public Node? ParseAll()
        {
            if (tokens.Count == 0) return Node.True;
            var node = ParseOr();
            while (_i < tokens.Count)
            {
                var t = tokens[_i];
                if (t.Kind == TokenKind.Close) { errors.Add(new DiagnosticQueryError(t.Position, 1, "Unbalanced closing parenthesis.", ["remove the )"])); _i++; }
                else { var n = ParseOr(); node = n is null ? node : node is null ? n : Node.And(node, n); if (_i < tokens.Count && tokens[_i].Kind == t.Kind && tokens[_i].Position == t.Position) _i++; }
            }
            return node;
        }

        private Node? ParseOr()
        {
            var left = ParseAnd();
            while (Peek is { Kind: TokenKind.Or } or)
            {
                _i++;
                var right = ParseAnd();
                if (right is null) { errors.Add(new DiagnosticQueryError(or.Position, or.Length, "OR needs a condition after it.", [])); break; }
                left = left is null ? right : Node.Or(left, right);
            }
            return left;
        }

        private Node? ParseAnd()
        {
            var left = ParseNot();
            while (Peek is { } t && t.Kind is TokenKind.And or TokenKind.Term or TokenKind.Not or TokenKind.Open)
            {
                var explicitAnd = t.Kind == TokenKind.And;
                if (explicitAnd) _i++;
                var right = ParseNot();
                if (right is null)
                {
                    if (explicitAnd) errors.Add(new DiagnosticQueryError(t.Position, t.Length, "AND needs a condition after it.", []));
                    break;
                }
                left = left is null ? right : Node.And(left, right);
            }
            return left;
        }

        private Node? ParseNot()
        {
            if (Peek is not { } t) return null;
            if (t.Kind == TokenKind.Not)
            {
                _i++;
                var inner = ParseNot();
                if (inner is null) { errors.Add(new DiagnosticQueryError(t.Position, t.Length, "NOT needs a condition after it.", [])); return Node.True; }
                return Node.Not(inner);
            }
            if (t.Kind == TokenKind.Open)
            {
                if (++_depth > 32) { errors.Add(new DiagnosticQueryError(t.Position, 1, "Parentheses are nested too deeply.", [])); _i = tokens.Count; return Node.True; }
                _i++;
                var inner = ParseOr();
                _depth--;
                if (Peek is { Kind: TokenKind.Close }) _i++;
                else errors.Add(new DiagnosticQueryError(t.Position, 1, "This parenthesis is not closed.", ["add a )"]));
                if (inner is null) { errors.Add(new DiagnosticQueryError(t.Position, 2, "Empty parentheses.", [])); return Node.True; }
                return inner;
            }
            if (t.Kind != TokenKind.Term) return null;
            _i++;
            return ParseTerm(t);
        }

        private Node ParseTerm(Token token)
        {
            var raw = token.Text;
            var offset = token.Position;
            var negate = false;
            while (raw.Length > 1 && (raw[0] == '-' || raw[0] == '!')) { negate = !negate; raw = raw[1..]; offset++; }
            var node = ParseSingle(raw, offset, token.Quoted);
            return negate ? Node.Not(node) : node;
        }

        private Node ParseSingle(string raw, int position, bool quoted)
        {
            // key, operator, value
            var i = 0;
            while (i < raw.Length && char.IsAsciiLetter(raw[i])) i++;
            var key = raw[..i].ToLowerInvariant();
            var opStart = i;
            string op = "";
            foreach (var candidate in new[] { ">=", "<=", "!=", "==", "=", ":", "~", "<", ">" })
                if (raw.AsSpan(i).StartsWith(candidate, StringComparison.Ordinal)) { op = candidate; break; }
            if (key.Length == 0 || op.Length == 0)
            {
                errors.Add(new DiagnosticQueryError(position, Math.Max(1, raw.Length),
                    $"\"{raw}\" is not a condition; write key=value, for example svc=22.", KeySuggestions(key.Length == 0 ? raw : key)));
                return Node.True;
            }
            if (!Keys.Contains(key))
            {
                errors.Add(new DiagnosticQueryError(position, key.Length, $"Unknown key \"{key}\".", KeySuggestions(key)));
                return Node.True;
            }
            var valueText = raw[(opStart + op.Length)..];
            var valuePosition = position + opStart + op.Length;
            if (valueText.Length == 0)
            {
                errors.Add(new DiagnosticQueryError(position, raw.Length, $"\"{key}\" needs a value.", ExampleFor(key)));
                return Node.True;
            }
            return key switch
            {
                "text" => Text(op, valueText, position, raw.Length),
                "t" => Time(op, valueText, valuePosition, position, raw.Length),
                "dur" => Duration(op, valueText, valuePosition, position, raw.Length),
                "cert" => Certainty(op, valueText, valuePosition),
                _ => List(key, op, valueText, valuePosition, position, raw.Length, quoted)
            };
        }

        private static readonly string[] EqualityOps = ["=", "==", ":", "!="];

        private bool CheckEquality(string key, string op, int position, int length)
        {
            if (Array.IndexOf(EqualityOps, op) >= 0) return true;
            errors.Add(new DiagnosticQueryError(position, length, $"\"{key}\" supports only = and !=.", [key + "=..."]));
            return false;
        }

        private Node List(string key, string op, string valueText, int valuePosition, int position, int length, bool quoted)
        {
            if (!CheckEquality(key, op, position, length)) return Node.True;
            var parts = quoted ? [valueText] : valueText.Split('|', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) { errors.Add(new DiagnosticQueryError(position, length, $"\"{key}\" needs a value.", ExampleFor(key))); return Node.True; }
            var tests = new List<Func<Facts, bool>>();
            var cursor = valuePosition;
            foreach (var part in parts)
            {
                var test = Value(key, part.Trim(), cursor, part.Length);
                if (test is not null) tests.Add(test);
                cursor += part.Length + 1;
            }
            if (tests.Count == 0) return Node.True;
            var any = tests.ToArray();
            Node node = new Node(f => { foreach (var t in any) if (t(f)) return true; return false; });
            return op == "!=" ? Node.Not(node) : node;
        }

        private Func<Facts, bool>? Value(string key, string value, int position, int length)
        {
            switch (key)
            {
                case "svc": return Number(key, value, 0xFF, names.Services, position, length) is { } s ? f => f.Sid == s : null;
                case "sub": return Number(key, value, 0xFF, names.SubFunctions, position, length) is { } b ? f => f.Sub == b : null;
                case "nrc": return Number(key, value, 0xFF, names.Nrcs, position, length) is { } n ? f => f.Nrc == n : null;
                case "did": return Number(key, value, 0xFFFF, names.Dids, position, length) is { } d ? f => f.Dids.Contains(d) : null;
                case "rid": return Number(key, value, 0xFFFF, names.Rids, position, length) is { } r ? f => f.Rids.Contains(r) : null;
                case "dtc": return Dtc(value, position, length);
                case "ecu": return Ecu(value, position, length);
                case "kind": return Kind(value, position, length);
                case "proto": return Proto(value, position, length);
                default: return null;
            }
        }

        private int? Number(string key, string value, int max, Dictionary<string, int[]> aliases, int position, int length)
        {
            var hex = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value;
            if (hex.Length > 0 && hex.All(Uri.IsHexDigit))
            {
                if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var n) && n <= max && hex.Length <= 8) return n;
                errors.Add(new DiagnosticQueryError(position, length, $"\"{value}\" is larger than the {key} range (00..{max:X}).", []));
                return null;
            }
            if (aliases.TryGetValue(value.ToLowerInvariant(), out var hit) && hit.Length > 0)
            {
                if (hit.Length == 1) return hit[0];
                errors.Add(new DiagnosticQueryError(position, length, $"\"{value}\" is ambiguous ({hit.Length} identifiers).",
                    hit.Take(5).Select(h => $"{key}=0x{h:X}").ToArray()));
                return null;
            }
            errors.Add(new DiagnosticQueryError(position, length, $"\"{value}\" is not a hexadecimal number or a known {key} name.",
                Similar(value, aliases.Keys).Select(s => $"{key}={s}").ToArray()));
            return null;
        }

        private Func<Facts, bool>? Dtc(string value, int position, int length)
        {
            var v = value.ToUpperInvariant();
            if (v.Length == 5 && "PCBU".Contains(v[0]) && v[1..].All(Uri.IsHexDigit))
                return f => f.HasSaeDtc(v);
            var hex = v.StartsWith("0X", StringComparison.Ordinal) ? v[2..] : v;
            if (hex.Length is >= 4 and <= 6 && hex.All(Uri.IsHexDigit))
            {
                var code = int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                var digits = hex.Length;
                return f => f.Dtcs.Any(d => d == code || (digits <= 4 && d > 0xFFFF && (d >> 8) == code));
            }
            if (names.Dtcs.TryGetValue(value.ToLowerInvariant(), out var hit) && hit.Length > 0)
                return f => hit.Any(h => f.Dtcs.Contains(h));
            errors.Add(new DiagnosticQueryError(position, length,
                $"\"{value}\" is not a DTC: use a code such as P0420, a hexadecimal number such as 0x123456 or a name from the loaded catalog.",
                Similar(value, names.Dtcs.Keys).Select(s => "dtc=" + s).DefaultIfEmpty("dtc=P0420").ToArray()));
            return null;
        }

        private Func<Facts, bool>? Ecu(string value, int position, int length)
        {
            var hex = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : null;
            if (hex is not null)
            {
                if (hex.Length > 0 && hex.Length <= 8 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id))
                    return f => f.Identifiers.Contains(id);
                errors.Add(new DiagnosticQueryError(position, length, $"\"{value}\" is not a CAN identifier.", ["ecu=0x7E0"]));
                return null;
            }
            if (value.Contains('*'))
            {
                var pattern = "^" + System.Text.RegularExpressions.Regex.Escape(value).Replace("\\*", ".*") + "$";
                var rx = new System.Text.RegularExpressions.Regex(pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
                    TimeSpan.FromMilliseconds(200));
                return f => { try { return rx.IsMatch(f.Row.Ecu ?? ""); } catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { return false; } };
            }
            return f => string.Equals(f.Row.Ecu, value, StringComparison.OrdinalIgnoreCase);
        }

        private Func<Facts, bool>? Kind(string value, int position, int length)
        {
            var v = value.ToLowerInvariant();
            if (!KindValues.Contains(v))
            {
                errors.Add(new DiagnosticQueryError(position, length, $"\"{value}\" is not a conversation kind.", KindValues.Select(k => "kind=" + k).ToArray()));
                return null;
            }
            return f => f.IsKind(v);
        }

        private Func<Facts, bool>? Proto(string value, int position, int length)
        {
            var v = value.ToLowerInvariant();
            if (v is "uds") return f => f.Row.Protocol == RecognitionProtocol.Uds;
            if (v is "obd") return f => f.Row.Protocol == RecognitionProtocol.Obd;
            if (v is "j1939" or "j1939dm" or "dm") return f => f.Row.Protocol == RecognitionProtocol.J1939Dm;
            if (v is "kwp") return f => f.Row.Protocol == RecognitionProtocol.Kwp;
            errors.Add(new DiagnosticQueryError(position, length, $"\"{value}\" is not a protocol.", ["proto=uds", "proto=obd", "proto=j1939", "proto=kwp"]));
            return null;
        }

        private Node Certainty(string op, string value, int valuePosition)
        {
            RecognitionConfidence? level = value.ToLowerInvariant() switch
            {
                "confirmed" => RecognitionConfidence.Confirmed,
                "probable" => RecognitionConfidence.Probable,
                "hypothetical" => RecognitionConfidence.Hypothetical,
                _ => null
            };
            if (level is null)
            {
                errors.Add(new DiagnosticQueryError(valuePosition, value.Length, $"\"{value}\" is not a certainty level.",
                    ["cert=confirmed", "cert=probable", "cert=hypothetical"]));
                return Node.True;
            }
            var l = level.Value;
            return new Node(f => Compare(op, f.Row.Confidence.CompareTo(l)));
        }

        private Node Text(string op, string value, int position, int length)
        {
            if (op is not ("~" or "=" or ":" or "=="))
            {
                errors.Add(new DiagnosticQueryError(position, length, "\"text\" supports ~ (contains).", ["text~\"substring\""]));
                return Node.True;
            }
            return new Node(f => f.Contains(value));
        }

        private Node Time(string op, string value, int valuePosition, int position, int length)
        {
            var origin = options.OriginNanoseconds;
            if (op == ":" && value.Contains(".."))
            {
                var parts = value.Split("..", 2);
                var a = Seconds(parts[0]);
                var b = Seconds(parts[1]);
                if ((parts[0].Length > 0 && a is null) || (parts[1].Length > 0 && b is null) || (a is null && b is null))
                {
                    errors.Add(new DiagnosticQueryError(valuePosition, value.Length, "A time range is written t:1.5..3 (seconds, either end may be left out).", ["t:1.5..3"]));
                    return Node.True;
                }
                var lo = a is null ? long.MinValue : origin + (long)(a.Value * 1e9);
                var hi = b is null ? long.MaxValue : origin + (long)(b.Value * 1e9);
                return new Node(f => f.Row.TimestampNanoseconds >= lo && f.Row.TimestampNanoseconds <= hi);
            }
            var seconds = Seconds(value);
            if (seconds is null)
            {
                errors.Add(new DiagnosticQueryError(valuePosition, value.Length, "A time is a number of seconds.", ["t>=2", "t:1.5..3"]));
                return Node.True;
            }
            var ns = origin + (long)(seconds.Value * 1e9);
            var effective = op == ":" ? ">=" : op;
            if (effective is "~")
            {
                errors.Add(new DiagnosticQueryError(position, length, "\"t\" supports : = != < <= > >=.", ["t>=2"]));
                return Node.True;
            }
            return new Node(f => Compare(effective, f.Row.TimestampNanoseconds.CompareTo(ns)));
        }

        private Node Duration(string op, string value, int valuePosition, int position, int length)
        {
            if (op is ":" or "~")
            {
                errors.Add(new DiagnosticQueryError(position, length, "\"dur\" supports = != < <= > >=.", ["dur>50ms"]));
                return Node.True;
            }
            var unit = 1.0;
            var number = value;
            if (value.EndsWith("ms", StringComparison.OrdinalIgnoreCase)) number = value[..^2];
            else if (value.EndsWith("us", StringComparison.OrdinalIgnoreCase)) { number = value[..^2]; unit = 0.001; }
            else if (value.EndsWith('s') || value.EndsWith('S')) { number = value[..^1]; unit = 1000; }
            if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) || !double.IsFinite(d) || d < 0)
            {
                errors.Add(new DiagnosticQueryError(valuePosition, value.Length, "A duration is a number with ms, us or s (default ms).", ["dur>50ms", "dur<=1.5s"]));
                return Node.True;
            }
            var ms = d * unit;
            return new Node(f => f.DurationMs is { } x && Compare(op, x.CompareTo(ms)));
        }

        private static double? Seconds(string text) =>
            text.Length > 0 && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;

        private static IReadOnlyList<string> KeySuggestions(string key) =>
            Similar(key, Keys).Concat(Keys.Where(k => k.StartsWith(key, StringComparison.OrdinalIgnoreCase))).Distinct().Take(5).Select(k => k + "=").ToArray();

        private static IReadOnlyList<string> ExampleFor(string key) => key switch
        {
            "svc" => ["svc=22"], "sub" => ["sub=03"], "did" => ["did=F190"], "rid" => ["rid=FF00"], "nrc" => ["nrc=31"],
            "dtc" => ["dtc=P0420"], "ecu" => ["ecu=0x7E0"], "kind" => KindValues.Select(k => "kind=" + k).ToArray(),
            _ => []
        };
    }

    internal static bool Compare(string op, int c) => op switch
    {
        "<" => c < 0,
        "<=" => c <= 0,
        ">" => c > 0,
        ">=" => c >= 0,
        "!=" => c != 0,
        _ => c == 0
    };

    internal static IEnumerable<string> Similar(string value, IEnumerable<string> candidates)
    {
        var v = value.ToLowerInvariant();
        return candidates.Select(c => (Candidate: c, Score: Distance(v, c.ToLowerInvariant(), 3)))
            .Where(x => x.Score <= 2 || x.Candidate.Contains(v, StringComparison.OrdinalIgnoreCase) && v.Length >= 2)
            .OrderBy(x => x.Score).ThenBy(x => x.Candidate, StringComparer.Ordinal).Take(5).Select(x => x.Candidate);
    }

    private static int Distance(string a, string b, int cap)
    {
        if (Math.Abs(a.Length - b.Length) > cap) return cap + 1;
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    // ------------------------------------------------------------------------------------------ nodes

    internal sealed class Node(Func<Facts, bool> eval)
    {
        public static readonly Node True = new(_ => true);
        public bool Eval(Facts f) => eval(f);
        public static Node And(Node a, Node b) => new(f => a.Eval(f) && b.Eval(f));
        public static Node Or(Node a, Node b) => new(f => a.Eval(f) || b.Eval(f));
        public static Node Not(Node a) => new(f => !a.Eval(f));
    }

    // ------------------------------------------------------------------------------------------ names

    internal sealed class Names
    {
        public readonly Dictionary<string, int[]> Services = new(StringComparer.Ordinal);
        public readonly Dictionary<string, int[]> SubFunctions = new(StringComparer.Ordinal);
        public readonly Dictionary<string, int[]> Nrcs = new(StringComparer.Ordinal);
        public readonly Dictionary<string, int[]> Dids = new(StringComparer.Ordinal);
        public readonly Dictionary<string, int[]> Rids = new(StringComparer.Ordinal);
        public readonly Dictionary<string, int[]> Dtcs = new(StringComparer.Ordinal);

        public Names(DiagnosticQueryOptions options)
        {
            foreach (var (id, name) in StandardServices) Add(Services, name, id);
            for (var nrc = 0; nrc <= 0xFF; nrc++)
                if (UdsServiceDecoder.IsStandardNrc((byte)nrc)) Add(Nrcs, UdsServiceDecoder.NrcName((byte)nrc), nrc);
            foreach (var info in StandardDidTable.All) Add(Dids, info.Name, info.Did);
            foreach (var id in new[] { 0xFF00, 0xFF01, 0xFF02, 0xE200, 0xE201 })
                if (StandardDidTable.RoutineName(id) is { } r) Add(Rids, r, id);
            foreach (var catalog in options.Catalogs)
            {
                foreach (var p in catalog.Parameters)
                {
                    Add(Dids, p.Name, p.Did);
                    if (!string.IsNullOrWhiteSpace(p.LongName)) Add(Dids, p.LongName, p.Did);
                }
                foreach (var d in catalog.DtcDefinitions) { Add(Dtcs, d.Name, d.Code); }
                foreach (var r in catalog.RoutineDefinitions) Add(Rids, r.Name, r.Identifier);
            }
        }

        private static void Add(Dictionary<string, int[]> map, string name, int id)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            var key = name.Trim().ToLowerInvariant();
            map[key] = map.TryGetValue(key, out var existing) ? existing.Contains(id) ? existing : [.. existing, id] : [id];
        }

        private static readonly (int Id, string Name)[] StandardServices =
        [
            (0x10, "DiagnosticSessionControl"), (0x11, "EcuReset"), (0x14, "ClearDiagnosticInformation"), (0x19, "ReadDTCInformation"),
            (0x22, "ReadDataByIdentifier"), (0x23, "ReadMemoryByAddress"), (0x24, "ReadScalingDataByIdentifier"), (0x27, "SecurityAccess"),
            (0x28, "CommunicationControl"), (0x29, "Authentication"), (0x2A, "ReadDataByPeriodicIdentifier"),
            (0x2C, "DynamicallyDefineDataIdentifier"), (0x2E, "WriteDataByIdentifier"), (0x2F, "InputOutputControlByIdentifier"),
            (0x31, "RoutineControl"), (0x34, "RequestDownload"), (0x35, "RequestUpload"), (0x36, "TransferData"),
            (0x37, "RequestTransferExit"), (0x38, "RequestFileTransfer"), (0x3D, "WriteMemoryByAddress"), (0x3E, "TesterPresent"),
            (0x83, "AccessTimingParameter"), (0x84, "SecuredDataTransmission"), (0x85, "ControlDTCSetting"),
            (0x86, "ResponseOnEvent"), (0x87, "LinkControl")
        ];
    }

    // ------------------------------------------------------------------------------------------ facts

    /// <summary>Lazily derived properties of one row. Created once per evaluation.</summary>
    public sealed class Facts(DiagnosticConversationRow row)
    {
        private static readonly HashSet<int> SubFunctionServices = [0x10, 0x11, 0x19, 0x27, 0x28, 0x29, 0x31, 0x3E, 0x83, 0x84, 0x85, 0x86, 0x87];

        private int? _sid;
        private bool _sidDone;
        private HashSet<int>? _dids, _rids, _dtcs;
        private HashSet<uint>? _ids;
        private double? _duration;
        private bool _durationDone;
        private string? _haystack;

        public DiagnosticConversationRow Row { get; } = row;
        private DiagnosticTransaction? Tx => Row.Conversation.Transaction;
        private byte[]? Request => Tx?.Request?.Payload;

        public int? Sid
        {
            get
            {
                if (_sidDone) return _sid;
                _sidDone = true;
                if (Tx is { } t) _sid = t.Decoded.ServiceId == 0 && Request is { Length: > 0 } ? Request[0] : t.Decoded.ServiceId;
                else if (Row.Protocol == RecognitionProtocol.Obd)
                    for (var mode = 1; mode <= 0x0A; mode++)
                        if (ObdPidCatalog.ModeName((byte)mode) == Row.Service) { _sid = mode; break; }
                return _sid;
            }
        }

        public int? Sub => Sid is { } s && SubFunctionServices.Contains(s) && Request is { Length: > 1 } r && Row.Protocol != RecognitionProtocol.Obd ? r[1] & 0x7F : null;

        public int? Nrc => Row.Conversation.NegativeResponseCode;

        public HashSet<int> Dids
        {
            get
            {
                if (_dids is not null) return _dids;
                _dids = [];
                if (Tx is { } t)
                {
                    foreach (var v in t.Decoded.Values) if (v.Did is { } d) _dids.Add(d);
                    if (Request is { Length: >= 3 } r && r[0] is 0x22 or 0x24 or 0x2A)
                        for (var i = 1; i + 1 < r.Length; i += 2) _dids.Add((r[i] << 8) | r[i + 1]);
                    else if (Request is { Length: >= 3 } w && w[0] is 0x2E or 0x2F) _dids.Add((w[1] << 8) | w[2]);
                }
                return _dids;
            }
        }

        public HashSet<int> Rids
        {
            get
            {
                if (_rids is not null) return _rids;
                _rids = [];
                if (Request is { Length: >= 4 } r && r[0] == 0x31) _rids.Add((r[2] << 8) | r[3]);
                return _rids;
            }
        }

        public HashSet<int> Dtcs
        {
            get
            {
                if (_dtcs is not null) return _dtcs;
                _dtcs = [];
                if (Tx is { } t) foreach (var d in t.Decoded.Dtcs) _dtcs.Add(d.Code);
                return _dtcs;
            }
        }

        public HashSet<uint> Identifiers
        {
            get
            {
                if (_ids is not null) return _ids;
                _ids = [];
                if (Tx is { } t)
                {
                    if (t.Request is { } q) _ids.Add(q.Identifier);
                    foreach (var r in t.Responses) _ids.Add(r.Identifier);
                }
                return _ids;
            }
        }

        public bool HasSaeDtc(string code)
        {
            foreach (var d in Dtcs) if (SaeCode(d) == code) return true;
            if (Tx is { } t) foreach (var d in t.Decoded.Dtcs) if (string.Equals(d.CodeText, code, StringComparison.OrdinalIgnoreCase)) return true;
            // OBD conversations carry their codes in the subject text only.
            return Row.Conversation.HasDtc && Row.Subject.Contains(code, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>SAE J2012 text (P/C/B/U + four hex digits) of a 2- or 3-byte UDS DTC number (the failure-type byte is ignored).</summary>
        public static string SaeCode(int dtc)
        {
            var two = dtc > 0xFFFF ? dtc >> 8 : dtc;
            var letter = "PCBU"[(two >> 14) & 3];
            return string.Create(CultureInfo.InvariantCulture, $"{letter}{(two >> 12) & 3:X1}{(two >> 8) & 0xF:X1}{(two >> 4) & 0xF:X1}{two & 0xF:X1}");
        }

        public double? DurationMs
        {
            get
            {
                if (_durationDone) return _duration;
                _durationDone = true;
                if (Tx is { } t) _duration = t.ResponseTimeMilliseconds ?? (t.EndTimestampNanoseconds - t.StartTimestampNanoseconds) / 1e6;
                return _duration;
            }
        }

        public bool IsKind(string kind) => kind switch
        {
            "request" => Tx?.Request is not null,
            "response" => Tx is { } t ? t.Responses.Count > 0 : Row.ResponseText.Length > 0,
            "negative" => Row.OutcomeKind == ConversationOutcomeKind.Negative || Nrc is not null,
            "pending" => Tx is { } t && t.Responses.Any(r => r.Payload.Length >= 3 && r.Payload[0] == 0x7F && r.Payload[2] == 0x78),
            "positive" => Row.OutcomeKind == ConversationOutcomeKind.Ok,
            "noresponse" => Row.OutcomeKind == ConversationOutcomeKind.NoResponse,
            "suppressed" => Row.OutcomeKind == ConversationOutcomeKind.SuppressedResponse,
            "malformed" => Row.OutcomeKind == ConversationOutcomeKind.Malformed,
            "orphan" => Row.OutcomeKind == ConversationOutcomeKind.Orphan,
            _ => false
        };

        public bool Contains(string needle)
        {
            _haystack ??= string.Join('\n', Row.ProtocolText, Row.Ecu, Row.Service, Row.Subject, Row.RequestText, Row.ResponseText, Row.OutcomeText, Row.NrcText, Row.SourceText);
            return _haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);
        }
    }
}
