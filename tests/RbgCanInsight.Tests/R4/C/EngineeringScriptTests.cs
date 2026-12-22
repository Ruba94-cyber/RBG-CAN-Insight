using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace RbgCanInsight.Tests.R4.C;

/// <summary>Engineering scripts under tools/: every PowerShell script parses (only when pwsh is installed, otherwise
/// that check reports itself as not run) and every tools/ path a script names exists in the repository. The path check
/// runs everywhere and ignores build-output paths (bin/obj) that only exist after a build.</summary>
public sealed class EngineeringScriptTests
{
    private static readonly Regex ToolsPath = new(
        @"(?<![A-Za-z0-9_.])tools[\\/][A-Za-z0-9_.\\/\-]*[A-Za-z0-9_\-]", RegexOptions.CultureInvariant);

    private static string RepoRoot([CallerFilePath] string sourceFile = "")
    {
        for (var dir = new DirectoryInfo(Path.GetDirectoryName(sourceFile)!); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "RbgCanInsight.sln"))) return dir.FullName;
        throw new InvalidOperationException("RbgCanInsight.sln not found above " + sourceFile);
    }

    private static IReadOnlyList<string> Scripts()
    {
        var root = Path.Combine(RepoRoot(), "tools");
        return Directory.EnumerateFiles(root, "*.ps1", SearchOption.AllDirectories)
            .Where(p => !IsBuildOutput(Path.GetRelativePath(root, p)))
            .Select(p => Path.GetRelativePath(RepoRoot(), p).Replace('\\', '/'))
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool IsBuildOutput(string relativePath)
    {
        var parts = relativePath.Split('/', '\\');
        return parts.Any(part => part is "bin" or "obj");
    }

    public static TheoryData<string> ScriptData()
    {
        var data = new TheoryData<string>();
        foreach (var script in Scripts()) data.Add(script);
        return data;
    }

    [Fact]
    public void ToolsFolderContainsPowerShellScripts()
    {
        Assert.NotEmpty(Scripts());
    }

    [Theory]
    [MemberData(nameof(ScriptData))]
    public void EveryToolsScriptNamesOnlyExistingToolsPaths(string script)
    {
        var root = RepoRoot();
        var text = File.ReadAllText(Path.Combine(root, script));
        var missing = new List<string>();
        foreach (Match match in ToolsPath.Matches(text))
        {
            var path = match.Value.Replace('\\', '/');
            if (path.Contains("/bin/", StringComparison.Ordinal) || path.Contains("/obj/", StringComparison.Ordinal)) continue;
            var full = Path.Combine(root, path);
            if (!File.Exists(full) && !Directory.Exists(full)) missing.Add(path);
        }
        Assert.True(missing.Count == 0, $"{script} names paths that do not exist: {string.Join(", ", missing.Distinct())}");
    }

    [Fact]
    public void PowerShellScriptsParseWhenPwshIsInstalled()
    {
        if (!PwshAvailable())
        {
            // xUnit 2 has no runtime skip; this check is reported as not run on machines without pwsh.
            Console.WriteLine("pwsh not found: PowerShell parse check not run.");
            return;
        }

        var root = RepoRoot();
        var failures = new List<string>();
        foreach (var script in Scripts())
        {
            var startInfo = new ProcessStartInfo("pwsh")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            // The script path goes through the environment, never through the command text.
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-Command");
            startInfo.ArgumentList.Add(
                "$ErrorActionPreference='Stop'; $t=$null; $e=$null; " +
                "[System.Management.Automation.Language.Parser]::ParseFile($env:RBG_PS1_PATH, [ref]$t, [ref]$e) | Out-Null; " +
                "if ($e -and $e.Count -gt 0) { $e | ForEach-Object { Write-Error $_.Message }; exit 1 }");
            startInfo.Environment["RBG_PS1_PATH"] = Path.Combine(root, script);
            using var process = Process.Start(startInfo)!;
            var stderr = process.StandardError.ReadToEnd();
            process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(60_000))
            {
                process.Kill(entireProcessTree: true);
                failures.Add($"{script}: parser timed out");
                continue;
            }
            if (process.ExitCode != 0) failures.Add($"{script}: {stderr.Trim()}");
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private static bool PwshAvailable()
    {
        try
        {
            using var probe = Process.Start(new ProcessStartInfo("pwsh", "-NoProfile -Command exit 0")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            });
            if (probe is null) return false;
            probe.StandardOutput.ReadToEnd();
            probe.StandardError.ReadToEnd();
            return probe.WaitForExit(30_000) && probe.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
