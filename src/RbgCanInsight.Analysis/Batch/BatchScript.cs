using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RbgCanInsight.Analysis.Batch;

public sealed class BatchScriptException(string message) : Exception(message);

/// <summary>One command of a batch script: <see cref="Command"/> plus its argument list (no shell, no quoting rules).</summary>
public sealed record BatchStep(string Name, string Command, IReadOnlyList<string> Args, bool ContinueOnError, bool Parallel);

public sealed record BatchScript(string Name, IReadOnlyDictionary<string, string> Variables, bool StopOnError, IReadOnlyList<BatchStep> Steps);

/// <summary>Reads <c>*.rbgbatch.json</c>: either a JSON array of steps, or an object
/// <c>{ "name", "vars": {..}, "stopOnError": true, "steps": [ {"name","command","args":[..],"continueOnError","parallel"} ] }</c>.
/// Arguments may use <c>${name}</c>; <c>$${</c> writes a literal <c>${</c>. The built-in variables are
/// <c>scriptDir</c>, <c>scriptName</c> and <c>step</c> (the 1-based step number).</summary>
public static partial class BatchScriptParser
{
    public const int MaxSteps = 10_000;
    public const int MaxArguments = 256;
    public const int MaxScriptBytes = 4 * 1024 * 1024;

    public static BatchScript Parse(string json, string defaultName = "batch")
    {
        if (json is null) throw new BatchScriptException("The batch script is missing.");
        if (Encoding.UTF8.GetByteCount(json) > MaxScriptBytes)
            throw new BatchScriptException($"The batch script is too large (limit {MaxScriptBytes / (1024 * 1024)} MiB).");
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, MaxDepth = 16 }); }
        catch (JsonException ex) { throw new BatchScriptException("The batch script is not valid JSON: " + ex.Message); }
        using (doc)
        {
            var root = doc.RootElement;
            var name = defaultName;
            var vars = new Dictionary<string, string>(StringComparer.Ordinal);
            var stop = true;
            JsonElement steps;
            if (root.ValueKind == JsonValueKind.Array) steps = root;
            else if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String) name = n.GetString()!;
                if (root.TryGetProperty("stopOnError", out var s))
                    stop = s.ValueKind is JsonValueKind.True or JsonValueKind.False ? s.GetBoolean()
                        : throw new BatchScriptException("'stopOnError' must be true or false.");
                if (root.TryGetProperty("vars", out var v))
                {
                    if (v.ValueKind != JsonValueKind.Object) throw new BatchScriptException("'vars' must be an object of strings.");
                    foreach (var p in v.EnumerateObject())
                    {
                        if (!ValidName(p.Name)) throw new BatchScriptException($"Invalid variable name '{p.Name}'.");
                        vars[p.Name] = p.Value.ValueKind switch
                        {
                            JsonValueKind.String => p.Value.GetString()!,
                            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => p.Value.GetRawText(),
                            _ => throw new BatchScriptException($"Variable '{p.Name}' must be a string, number or boolean.")
                        };
                    }
                }
                if (!root.TryGetProperty("steps", out steps) || steps.ValueKind != JsonValueKind.Array)
                    throw new BatchScriptException("The batch script needs a 'steps' array.");
            }
            else throw new BatchScriptException("The batch script must be a JSON array of steps or an object with a 'steps' array.");

            var list = new List<BatchStep>();
            foreach (var step in steps.EnumerateArray())
            {
                if (list.Count >= MaxSteps) throw new BatchScriptException($"A batch script may have at most {MaxSteps} steps.");
                if (step.ValueKind != JsonValueKind.Object) throw new BatchScriptException($"Step {list.Count + 1} must be an object.");
                var number = list.Count + 1;
                if (!step.TryGetProperty("command", out var c) || c.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(c.GetString()))
                    throw new BatchScriptException($"Step {number} needs a 'command' string.");
                var command = c.GetString()!.Trim();
                if (command is "batch") throw new BatchScriptException($"Step {number}: a batch script cannot start another batch.");
                var args = new List<string>();
                if (step.TryGetProperty("args", out var a))
                {
                    if (a.ValueKind != JsonValueKind.Array) throw new BatchScriptException($"Step {number}: 'args' must be an array of strings.");
                    foreach (var item in a.EnumerateArray())
                    {
                        if (args.Count >= MaxArguments) throw new BatchScriptException($"Step {number} has more than {MaxArguments} arguments.");
                        args.Add(item.ValueKind switch
                        {
                            JsonValueKind.String => item.GetString()!,
                            JsonValueKind.Number => item.GetRawText(),
                            _ => throw new BatchScriptException($"Step {number}: every argument must be a string or number.")
                        });
                    }
                }
                var stepName = step.TryGetProperty("name", out var sn) && sn.ValueKind == JsonValueKind.String && sn.GetString()!.Length > 0
                    ? sn.GetString()! : $"{command}{(args.Count > 0 && !args[0].StartsWith('-') ? " " + args[0] : "")}".Trim();
                list.Add(new BatchStep(stepName, command, args, Flag(step, "continueOnError", number), Flag(step, "parallel", number)));
            }
            if (list.Count == 0) throw new BatchScriptException("The batch script has no steps.");
            return new BatchScript(name, vars, stop, list);
        }
    }

    private static bool Flag(JsonElement step, string name, int number) =>
        !step.TryGetProperty(name, out var v) ? false
            : v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean()
            : throw new BatchScriptException($"Step {number}: '{name}' must be true or false.");

    public static bool ValidName(string name) => VariableName().IsMatch(name);

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_.-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex VariableName();
}

/// <summary>Resolves <c>${name}</c> in script text.</summary>
public static partial class BatchVariables
{
    /// <exception cref="BatchScriptException">A variable is not defined.</exception>
    public static string Substitute(string text, IReadOnlyDictionary<string, string> variables)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.IndexOf('$') < 0) return text;
        const string Placeholder = "\u0001";
        var escaped = text.Replace("$${", Placeholder, StringComparison.Ordinal);
        var result = Reference().Replace(escaped, m =>
            variables.TryGetValue(m.Groups[1].Value, out var v) ? v : throw new BatchScriptException($"Undefined variable '${{{m.Groups[1].Value}}}'."));
        if (result.Contains("${", StringComparison.Ordinal)) throw new BatchScriptException($"Malformed variable reference in '{text}'.");
        return result.Replace(Placeholder, "${", StringComparison.Ordinal);
    }

    [GeneratedRegex(@"\$\{([A-Za-z_][A-Za-z0-9_.-]*)\}", RegexOptions.CultureInvariant)]
    private static partial Regex Reference();
}
