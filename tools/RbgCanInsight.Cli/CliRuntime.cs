using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace RbgCanInsight.Cli;

public enum CliFormat { Csv, Json, Jsonl }

/// <summary>Per-invocation state of the global options. Held in an <see cref="AsyncLocal{T}"/>, so in-process callers
/// (tests, batch steps running in parallel) never share it.</summary>
internal sealed class CliContext(CliFormat format, bool quiet, int threads, TextWriter rawOut)
{
    private static readonly AsyncLocal<CliContext?> Slot = new();
    public static CliContext? Current { get => Slot.Value; set => Slot.Value = value; }

    public CliFormat Format { get; } = format;
    public bool Quiet { get; } = quiet;
    public int Threads { get; } = threads;
    public TextWriter RawOut { get; } = rawOut;
    /// <summary>A table went to stdout, so the summary lines must not mix into it.</summary>
    public bool TableToStdout { get; set; }
}

/// <summary>Serialises a <see cref="ReportTable"/>. JSON schema <c>rbgcan.table/1</c>:
/// <c>{"schema":"rbgcan.table/1","headers":[..],"rows":[[..],..]}</c>; JSON lines: one object per row keyed by header
/// (a repeated header gets a numeric suffix). All values are strings, exactly as in the CSV.</summary>
internal static class CliTableFormatter
{
    public const string TableSchema = "rbgcan.table/1";
    public const string ResultSchema = "rbgcan.result/1";

    public static string Format(ReportTable table, CliFormat format, CancellationToken ct)
    {
        switch (format)
        {
            case CliFormat.Json:
            {
                using var stream = new MemoryStream();
                using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
                {
                    w.WriteStartObject();
                    w.WriteString("schema", TableSchema);
                    w.WriteStartArray("headers");
                    foreach (var h in table.Headers) w.WriteStringValue(h);
                    w.WriteEndArray();
                    w.WriteStartArray("rows");
                    foreach (var row in table.Rows)
                    {
                        ct.ThrowIfCancellationRequested();
                        w.WriteStartArray();
                        foreach (var c in row) w.WriteStringValue(c);
                        w.WriteEndArray();
                    }
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
            }
            case CliFormat.Jsonl:
            {
                var keys = UniqueKeys(table.Headers);
                var sb = new StringBuilder();
                foreach (var row in table.Rows)
                {
                    ct.ThrowIfCancellationRequested();
                    using var stream = new MemoryStream();
                    using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
                    {
                        w.WriteStartObject();
                        for (var i = 0; i < keys.Length; i++) w.WriteString(keys[i], i < row.Length ? row[i] : "");
                        w.WriteEndObject();
                    }
                    sb.Append(Encoding.UTF8.GetString(stream.ToArray())).Append('\n');
                }
                return sb.ToString();
            }
            default:
            {
                var sb = new StringBuilder();
                sb.Append(string.Join(",", table.Headers.Select(CliCommands.Csv))).Append('\n');
                foreach (var row in table.Rows)
                {
                    ct.ThrowIfCancellationRequested();
                    sb.Append(string.Join(",", row.Select(CliCommands.Csv))).Append('\n');
                }
                return sb.ToString();
            }
        }
    }

    private static string[] UniqueKeys(string[] headers)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var keys = new string[headers.Length];
        for (var i = 0; i < headers.Length; i++)
        {
            var h = headers[i];
            var n = seen.GetValueOrDefault(h);
            seen[h] = n + 1;
            keys[i] = n == 0 ? h : h + "_" + (n + 1).ToString(CultureInfo.InvariantCulture);
        }
        return keys;
    }

    /// <summary>The envelope printed instead of plain summary lines when <c>--format json|jsonl</c> is given.</summary>
    public static string Envelope(string command, int exitCode, IReadOnlyList<string> messages, bool indented)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = indented, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteString("schema", ResultSchema);
            w.WriteString("command", command);
            w.WriteNumber("exitCode", exitCode);
            w.WriteStartArray("messages");
            foreach (var m in messages) w.WriteStringValue(m);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray()).Replace("\r\n", "\n") + "\n";
    }
}

public static partial class CliCommands
{
    /// <summary>Runs the CLI in-process. Exit codes: 0 ok, 1 findings or errors, 2 usage. Global options
    /// (<c>--format</c>, <c>--quiet</c>, <c>--threads</c>) may appear anywhere in the argument list.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken ct = default)
    {
        CliFormat format;
        bool quiet;
        int threads;
        string[] rest;
        try { (rest, format, quiet, threads) = ExtractGlobals(args); }
        catch (UsageException ex)
        {
            await stderr.WriteLineAsync("Usage error: " + ex.Message);
            await stderr.WriteLineAsync("Run 'rbgcan --help' for usage.");
            return 2;
        }

        var isHelp = rest.Length == 0 || rest[0] is "--help" or "-h" or "help";
        var capture = new StringWriter();
        var previous = CliContext.Current;
        var context = new CliContext(format, quiet, threads, stdout);
        CliContext.Current = context;
        int code;
        try { code = await RunCoreAsync(rest, isHelp ? stdout : capture, stderr, ct); }
        finally { CliContext.Current = previous; }
        if (isHelp) return code;

        var lines = capture.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToArray();
        if (lines.Length == 0 || quiet) return code;
        if (context.TableToStdout)
            foreach (var l in lines) await stderr.WriteLineAsync(l);
        else if (format == CliFormat.Csv)
            foreach (var l in lines) await stdout.WriteLineAsync(l);
        else
            await stdout.WriteAsync(CliTableFormatter.Envelope(rest[0], code, lines, indented: format == CliFormat.Json));
        return code;
    }

    private static (string[] Remaining, CliFormat Format, bool Quiet, int Threads) ExtractGlobals(string[] args)
    {
        var rest = new List<string>(args.Length);
        var format = CliFormat.Csv;
        var quiet = false;
        var threads = 1;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--format":
                    if (++i >= args.Length) throw new UsageException("Option '--format' needs a value.");
                    format = args[i].ToLowerInvariant() switch
                    {
                        "csv" => CliFormat.Csv,
                        "json" => CliFormat.Json,
                        "jsonl" => CliFormat.Jsonl,
                        _ => throw new UsageException("--format expects csv, json or jsonl.")
                    };
                    break;
                case "--quiet":
                    quiet = true;
                    break;
                case "--threads":
                    if (++i >= args.Length) throw new UsageException("Option '--threads' needs a value.");
                    threads = int.TryParse(args[i], NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 64
                        ? n : throw new UsageException("--threads expects a whole number between 1 and 64.");
                    break;
                default:
                    rest.Add(args[i]);
                    break;
            }
        }
        return (rest.ToArray(), format, quiet, threads);
    }
}
