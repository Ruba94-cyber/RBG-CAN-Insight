using System.Globalization;

namespace RbgCanInsight.Analysis;

/// <summary>Shared wording for user-facing status lines so the same situation reads the same everywhere:
/// "{Action} failed: {reason}" for failures and "{n} {noun}" with a correct singular/plural noun for counts.</summary>
public static class StatusFormat
{
    /// <summary>"1 file", "3 files". The plural defaults to the singular plus "s".</summary>
    public static string Count(long count, string singular, string? plural = null)
        => string.Create(CultureInfo.InvariantCulture, $"{count:N0} ") + (count == 1 ? singular : plural ?? singular + "s");

    /// <summary>"Session save failed: reason". The action is a short noun phrase with no trailing punctuation.</summary>
    public static string Failure(string action, Exception exception) => Failure(action, exception.Message);

    public static string Failure(string action, string reason)
        => $"{action.TrimEnd(' ', '.', ':')} failed: {reason}";
}
