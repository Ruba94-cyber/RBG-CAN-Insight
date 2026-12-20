using System.Globalization;
using System.Text;

namespace RbgCanInsight.Analysis.Batch;

/// <summary>Supplies the numbers an assertion compares. Returns null for an unknown metric.</summary>
public interface IMetricSource
{
    double? Get(string metric, string? argument);
}

/// <summary>One comparison of a metric against a number.</summary>
public sealed record AssertionClause(string Metric, string? Argument, string Operator, double Value, string Text);

public sealed record AssertionOutcome(bool Passed, string Message);

/// <summary>A tiny pass/fail expression for CI use: <c>events.count(BusState) == 0 &amp;&amp; frames.count &gt; 100</c>.
/// Grammar: clause (("&amp;&amp;" | "and") clause)*; clause = metric op number; metric = name ("." name)* ["(" argument ")"];
/// op = == != &lt; &lt;= &gt; &gt;=. It is not a scripting language: no variables, functions or side effects.</summary>
public sealed class AssertionExpression
{
    public const int MaxLength = 1024;
    private readonly List<AssertionClause> _clauses;

    private AssertionExpression(string source, List<AssertionClause> clauses)
    {
        Source = source;
        _clauses = clauses;
    }

    public string Source { get; }
    public IReadOnlyList<AssertionClause> Clauses => _clauses;

    /// <exception cref="FormatException">The text is not a valid assertion; the message names the position.</exception>
    public static AssertionExpression Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new FormatException("The assertion is empty.");
        if (text.Length > MaxLength) throw new FormatException($"The assertion is longer than {MaxLength} characters.");
        var clauses = new List<AssertionClause>();
        var i = 0;
        while (true)
        {
            SkipWs(text, ref i);
            var start = i;
            var metric = ReadName(text, ref i);
            if (metric.Length == 0) throw Err("a metric name", text, i);
            string? argument = null;
            if (i < text.Length && text[i] == '(')
            {
                var close = text.IndexOf(')', i + 1);
                if (close < 0) throw Err("')'", text, text.Length);
                argument = text[(i + 1)..close].Trim().Trim('"', '\'');
                i = close + 1;
            }
            SkipWs(text, ref i);
            var op = ReadOperator(text, ref i);
            SkipWs(text, ref i);
            var numStart = i;
            while (i < text.Length && (char.IsAsciiDigit(text[i]) || text[i] is '.' or '-' or '+' or 'e' or 'E')) i++;
            if (!double.TryParse(text.AsSpan(numStart, i - numStart), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
                throw Err("a number", text, numStart);
            clauses.Add(new AssertionClause(metric, argument, op, value, text[start..i].Trim()));
            SkipWs(text, ref i);
            if (i >= text.Length) break;
            if (text.AsSpan(i).StartsWith("&&", StringComparison.Ordinal)) i += 2;
            else if (text.AsSpan(i).StartsWith("and ", StringComparison.OrdinalIgnoreCase)) i += 3;
            else throw Err("'&&' or the end of the assertion", text, i);
        }
        return new AssertionExpression(text.Trim(), clauses);
    }

    /// <summary>Evaluates every clause; an unknown metric is a <see cref="FormatException"/> (a usage error, not a failed check).</summary>
    public AssertionOutcome Evaluate(IMetricSource metrics)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        var sb = new StringBuilder();
        var passed = true;
        foreach (var c in _clauses)
        {
            var actual = metrics.Get(c.Metric, c.Argument)
                ?? throw new FormatException($"Unknown metric '{c.Metric}{(c.Argument is null ? "" : "(" + c.Argument + ")")}'.");
            var ok = c.Operator switch
            {
                "==" => actual == c.Value,
                "!=" => actual != c.Value,
                "<" => actual < c.Value,
                "<=" => actual <= c.Value,
                ">" => actual > c.Value,
                _ => actual >= c.Value
            };
            if (!ok)
            {
                passed = false;
                if (sb.Length > 0) sb.Append("; ");
                sb.Append(CultureInfo.InvariantCulture, $"{c.Text} is false (actual {actual.ToString("0.###", CultureInfo.InvariantCulture)})");
            }
        }
        return new AssertionOutcome(passed, passed ? "assertion holds" : sb.ToString());
    }

    private static void SkipWs(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

    private static string ReadName(string s, ref int i)
    {
        var start = i;
        while (i < s.Length && (char.IsAsciiLetterOrDigit(s[i]) || s[i] is '.' or '_' or '-')) i++;
        return s[start..i];
    }

    private static string ReadOperator(string s, ref int i)
    {
        foreach (var op in new[] { "==", "!=", "<=", ">=", "<", ">" })
            if (s.AsSpan(i).StartsWith(op, StringComparison.Ordinal)) { i += op.Length; return op; }
        throw Err("a comparison (==, !=, <, <=, >, >=)", s, i);
    }

    private static FormatException Err(string expected, string text, int position) =>
        new($"Expected {expected} at position {position + 1} of the assertion '{text}'.");
}
