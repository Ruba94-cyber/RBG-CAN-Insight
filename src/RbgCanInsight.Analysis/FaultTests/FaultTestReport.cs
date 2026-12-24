using System.Globalization;

namespace RbgCanInsight.Analysis.FaultTests;

/// <summary>What the bench expected as the reaction to a fault. Values are those of the report file.</summary>
public enum FaultReactionKind
{
    Signal = 0,
    Dtc = 1,
    Dm1 = 2,
    MessageMissing = 3
}

/// <summary>The stored definition of one test: enough to look for the reaction again in a recording.</summary>
public sealed record FaultReactionDefinition(
    FaultReactionKind Kind, string Message, string Signal, int Operator, string Value,
    string Dtc, int Spn, int Fmi, long LimitMs, long RecoveryLimitMs, long GapMs);

/// <summary>One executed test of the report. Times are milliseconds since the start of the measurement; 0 = did not happen.</summary>
public sealed record FaultTestRun(
    int Loop, int Test, string Requirement, string Message, string Signal, int FaultType, int ChangedFrames,
    long BenchReactionMs, long LimitMs, long BenchRecoveryMs, string BenchVerdict, string Remark, string Expected,
    long StartMs, long FaultMs, long RemovedMs, long EndMs, FaultReactionDefinition? Definition)
{
    public string FaultText => FaultType switch
    {
        1 => "Message blocked",
        2 => "Forced value",
        3 => "Offset",
        4 => "Wrong length",
        5 => "Inverted bits",
        6 => "Frozen data",
        7 => "Duplicated message",
        _ => $"Fault type {FaultType}"
    };
}

/// <summary>The CSV report of the fault reaction tests written by the RBG CANalyzer Suite.</summary>
public sealed record FaultTestReport(string Name, bool HasTimes, IReadOnlyList<FaultTestRun> Runs, int SkippedLines)
{
    private const string HeaderStart = "loop;test;requirement;message;fault;";
    private const int DefinitionAt = 17;
    private const int DefinitionFields = 25;
    private const long MaxBytes = 32L * 1024 * 1024;

    /// <summary>True when the file starts like such a report. Trace files also use .csv, so the content decides.</summary>
    public static bool IsReport(string path)
    {
        if (!path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Span<byte> head = stackalloc byte[HeaderStart.Length];
            return stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) == head.Length &&
                   System.Text.Encoding.ASCII.GetString(head) == HeaderStart;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static FaultTestReport Load(string path)
    {
        if (new FileInfo(path).Length > MaxBytes) throw new InvalidDataException("The test report is too large.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return Parse(Path.GetFileNameWithoutExtension(path), Decode(copy.GetBuffer().AsSpan(0, (int)copy.Length)));
    }

    /// <summary>CANalyzer writes ANSI text, other tools UTF-8: names with accents must survive both.</summary>
    private static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith("\uFEFF"u8)) bytes = bytes[3..];
        try { return new System.Text.UTF8Encoding(false, true).GetString(bytes); }
        catch (System.Text.DecoderFallbackException) { return System.Text.Encoding.Latin1.GetString(bytes); }
    }

    public static FaultTestReport Parse(string name, string text)
    {
        var lines = text.Split('\n');
        if (!lines[0].StartsWith(HeaderStart, StringComparison.Ordinal))
            throw new InvalidDataException("This file is not a test report of the RBG CANalyzer Suite.");
        var runs = new List<FaultTestRun>();
        var skipped = 0;
        var times = false;
        foreach (var raw in lines.Skip(1))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0) continue;
            var f = line.Split(';');
            if (f.Length < 11 || Number(f[0]) is not { } loop || Number(f[1]) is not { } test) { skipped++; continue; }
            string At(int i) => i < f.Length ? f[i].Trim() : "";
            long Time(int i) => Number(At(i)) ?? 0;
            var definition = f.Length >= DefinitionAt + DefinitionFields ? Definition(f.AsSpan(DefinitionAt)) : null;
            times |= definition is not null;
            runs.Add(new FaultTestRun((int)loop, (int)test, At(2), At(3), At(11), (int)Time(4), (int)Time(5),
                Time(6), Time(7), Time(8), At(9), At(10), At(12), Time(13), Time(14), Time(15), Time(16), definition));
        }
        return new FaultTestReport(name, times, runs, skipped);
    }

    private static FaultReactionDefinition? Definition(ReadOnlySpan<string> d)
    {
        var kind = Number(d[11]);
        if (kind is null or < 0 or > 3) return null;
        return new FaultReactionDefinition((FaultReactionKind)kind, d[3].Trim(), d[4].Trim(), (int)(Number(d[12]) ?? 0), d[6].Trim(),
            d[7].Trim(), (int)(Number(d[13]) ?? 0), (int)(Number(d[14]) ?? 0), Number(d[15]) ?? 0, Number(d[16]) ?? 0, Number(d[18]) ?? 0);
    }

    private static long? Number(string text) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
}
