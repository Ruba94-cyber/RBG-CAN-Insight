using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace RbgCanInsight.Analysis.Batch;

public sealed record BatchStepResult(
    int Index, string Name, string Command, IReadOnlyList<string> Args, int ExitCode, bool Skipped,
    IReadOnlyList<string> Output, IReadOnlyList<string> Errors);

/// <summary>Result of a batch run. <see cref="ExitCode"/> is 0 when every executed step returned 0, otherwise 1.</summary>
public sealed record BatchResult(string Script, IReadOnlyList<BatchStepResult> Steps)
{
    public int Passed => Steps.Count(s => !s.Skipped && s.ExitCode == 0);
    public int Failed => Steps.Count(s => !s.Skipped && s.ExitCode != 0);
    public int Skipped => Steps.Count(s => s.Skipped);
    public int ExitCode => Failed > 0 ? 1 : 0;
}

/// <summary>Runs the steps of a <see cref="BatchScript"/> through a caller-supplied executor (the CLI runs its own commands).
/// Steps run in order; consecutive steps marked <c>parallel</c> form a group that runs concurrently (at most
/// <c>maxThreads</c> at a time). After a group with a failing step the rest is skipped when the script stops on error and the
/// failing step has no <c>continueOnError</c>.</summary>
public static class BatchRunner
{
    public delegate Task<(int ExitCode, IReadOnlyList<string> Output, IReadOnlyList<string> Errors)> StepExecutor(
        IReadOnlyList<string> argv, CancellationToken cancellationToken);

    /// <summary>Resolves the variables of every step up front, so a script with an undefined variable fails before anything runs.</summary>
    public static IReadOnlyList<BatchStep> Resolve(BatchScript script, IReadOnlyDictionary<string, string> overrides, string scriptPath)
    {
        ArgumentNullException.ThrowIfNull(script);
        var vars = new Dictionary<string, string>(script.Variables, StringComparer.Ordinal);
        foreach (var (k, v) in overrides) vars[k] = v;
        var full = string.IsNullOrEmpty(scriptPath) ? "" : Path.GetFullPath(scriptPath);
        vars["scriptDir"] = full.Length == 0 ? "." : Path.GetDirectoryName(full) ?? ".";
        vars["scriptName"] = Path.GetFileName(scriptPath ?? "");
        var steps = new List<BatchStep>(script.Steps.Count);
        for (var i = 0; i < script.Steps.Count; i++)
        {
            var step = script.Steps[i];
            vars["step"] = (i + 1).ToString(CultureInfo.InvariantCulture);
            try
            {
                steps.Add(step with
                {
                    Name = BatchVariables.Substitute(step.Name, vars),
                    Command = BatchVariables.Substitute(step.Command, vars),
                    Args = step.Args.Select(a => BatchVariables.Substitute(a, vars)).ToArray()
                });
            }
            catch (BatchScriptException ex) { throw new BatchScriptException($"Step {i + 1}: {ex.Message}"); }
        }
        return steps;
    }

    public static async Task<BatchResult> RunAsync(
        BatchScript script, IReadOnlyList<BatchStep> resolved, StepExecutor executor, int maxThreads, bool stopOnError,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(resolved);
        ArgumentNullException.ThrowIfNull(executor);
        maxThreads = Math.Clamp(maxThreads, 1, 64);
        var results = new BatchStepResult?[resolved.Count];
        var stopped = false;
        var i = 0;
        while (i < resolved.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var end = i + 1;
            if (resolved[i].Parallel) while (end < resolved.Count && resolved[end].Parallel) end++;
            if (stopped)
            {
                for (var k = i; k < end; k++) results[k] = Make(k, resolved[k], 0, true, [], []);
                i = end;
                continue;
            }
            using var gate = new SemaphoreSlim(maxThreads);
            var group = Enumerable.Range(i, end - i).Select(async k =>
            {
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    var argv = new List<string> { resolved[k].Command };
                    argv.AddRange(resolved[k].Args);
                    var (exit, output, errors) = await executor(argv, cancellationToken).ConfigureAwait(false);
                    results[k] = Make(k, resolved[k], exit, false, output, errors);
                }
                finally { gate.Release(); }
            }).ToArray();
            await Task.WhenAll(group).ConfigureAwait(false);
            if (stopOnError)
                for (var k = i; k < end; k++)
                    if (results[k]!.ExitCode != 0 && !resolved[k].ContinueOnError) stopped = true;
            i = end;
        }
        return new BatchResult(script.Name, results.Select(r => r!).ToArray());
    }

    private static BatchStepResult Make(int index, BatchStep step, int exit, bool skipped, IReadOnlyList<string> output, IReadOnlyList<string> errors) =>
        new(index + 1, step.Name, step.Command, step.Args, exit, skipped, output, errors);

    /// <summary>Stable JSON of a result (schema <c>rbgcan.batch-result/1</c>); no clock, no machine data.</summary>
    public static string ToJson(BatchResult result)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteString("schema", "rbgcan.batch-result/1");
            w.WriteString("script", result.Script);
            w.WriteNumber("exitCode", result.ExitCode);
            w.WriteNumber("passed", result.Passed);
            w.WriteNumber("failed", result.Failed);
            w.WriteNumber("skipped", result.Skipped);
            w.WriteStartArray("steps");
            foreach (var s in result.Steps)
            {
                w.WriteStartObject();
                w.WriteNumber("index", s.Index);
                w.WriteString("name", s.Name);
                w.WriteString("command", s.Command);
                w.WriteStartArray("args");
                foreach (var a in s.Args) w.WriteStringValue(a);
                w.WriteEndArray();
                w.WriteNumber("exitCode", s.ExitCode);
                w.WriteBoolean("skipped", s.Skipped);
                w.WriteStartArray("output");
                foreach (var l in s.Output) w.WriteStringValue(l);
                w.WriteEndArray();
                w.WriteStartArray("errors");
                foreach (var l in s.Errors) w.WriteStringValue(l);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray()).Replace("\r\n", "\n") + "\n";
    }
}
