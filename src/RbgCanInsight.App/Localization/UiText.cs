using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;

namespace RbgCanInsight.App.Localization;

/// <summary>Interface texts. The English text written in the XAML is the key, so a text without a translation
/// simply stays in English. The language is read once at startup and changes at the next start.</summary>
public static class UiText
{
    private static IReadOnlyDictionary<string, string> _texts = new Dictionary<string, string>();
    private static IReadOnlyList<MessageTemplate> _templates = [];
    private static readonly ConcurrentDictionary<string, string> Shown = new(StringComparer.Ordinal);
    private const int MaxShown = 4096;

    public static IReadOnlyList<string> Languages { get; } = ["English", "Italiano"];

    public static bool IsItalian => _texts.Count > 0;

    public static void Use(int languageIndex)
    {
        _texts = languageIndex == 1 ? LoadItalian() : new Dictionary<string, string>();
        _templates = MessageTemplate.From(_texts);
        Shown.Clear();
    }

    public static string Get(string english) => _texts.TryGetValue(english, out var text) ? text : english;

    private static readonly Regex Numbers = new(@"\d(?:[\d.,]*\d)?", RegexOptions.CultureInvariant);

    /// <summary>A computed summary such as "8 frames · 0.5 s · 2 channel(s)": every part between the dots is looked up
    /// with its numbers masked. A part without a translation stays as it is; numbers are never changed.</summary>
    public static string Summary(string text)
    {
        if (_texts.Count == 0 || text.Length == 0) return text;
        return string.Join(" · ", text.Split(" · ").Select(part =>
        {
            var numbers = Numbers.Matches(part);
            if (!_texts.TryGetValue("summary:" + Numbers.Replace(part, "#"), out var shown)) return part;
            var next = 0;
            return string.Concat(shown.Select(c => c == '#' && next < numbers.Count ? numbers[next++].Value : c.ToString()));
        }));
    }

    /// <summary>A sentence written by the program, such as "Merged 2 traces into 40 frames: a.asc.": the sentences of the
    /// "msg:" keys are recognised with their {0} parts, which are copied unchanged. Anything else is read as a summary.</summary>
    [return: NotNullIfNotNull(nameof(text))]
    public static string? Message(string? text)
    {
        if (text is null || _texts.Count == 0 || string.IsNullOrWhiteSpace(text)) return text;
        if (Shown.TryGetValue(text, out var known)) return known;
        var shown = text.Contains('\n', StringComparison.Ordinal)
            ? string.Join('\n', text.Split('\n').Select(line => Line(line.TrimEnd('\r'))))
            : Line(text);
        if (Shown.Count >= MaxShown) Shown.Clear();
        Shown[text] = shown;
        return shown;
    }

    private const string Separator = " · ";

    private static string Line(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;
        if (!text.Contains(Separator, StringComparison.Ordinal)) return Sentence(text, whole: true) ?? Summary(text);
        // Only a sentence that itself has " · " may take the whole line: "Request: {0}" must not swallow the parts after it.
        return Sentence(text, whole: false) ?? string.Join(Separator, text.Split(Separator).Select(part =>
        {
            var words = part.Trim();
            if (words.Length == 0) return part;
            var shown = Sentence(words, whole: true) ?? Summary(words);
            return words.Length == part.Length ? shown : part.Replace(words, shown, StringComparison.Ordinal);
        }));
    }

    private static string? Sentence(string text, bool whole)
    {
        if (_texts.TryGetValue("msg:" + text, out var exact)) return exact;
        foreach (var template in _templates)
            if ((whole || template.HasSeparator) && template.Apply(text) is { } shown) return shown;
        return null;
    }

    private static readonly ConditionalWeakTable<DataGridColumn, string> HeaderKeys = [];

    internal static void RememberHeader(DataGridColumn column, string english) => HeaderKeys.AddOrUpdate(column, english);

    /// <summary>The English header of a column: saved column layouts stay valid in every language.</summary>
    public static string HeaderKey(DataGridColumn column) =>
        HeaderKeys.TryGetValue(column, out var english) ? english : column.Header?.ToString() ?? string.Empty;

    /// <summary>The twelve chapters of the interactive guide in Italian, or null when the interface is in English.</summary>
    public static IReadOnlyList<Dictionary<string, string>>? ItalianGuide()
    {
        if (!IsItalian) return null;
        using var stream = typeof(UiText).Assembly.GetManifestResourceStream("RbgCanInsight.guide.it.json");
        return stream is null ? null : JsonSerializer.Deserialize<List<Dictionary<string, string>>>(stream);
    }

    public static IReadOnlyDictionary<string, string> LoadItalian()
    {
        using var stream = typeof(UiText).Assembly.GetManifestResourceStream("RbgCanInsight.it.json");
        return stream is null
            ? new Dictionary<string, string>()
            : JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? [];
    }
}

/// <summary>One "msg:" sentence with {0}, {1}… parts. The parts are data (names, numbers, file paths) and are never changed.</summary>
internal sealed class MessageTemplate
{
    private static readonly Regex Part = new(@"\{(\d)\}", RegexOptions.CultureInvariant);
    private readonly string _prefix, _suffix, _shown;
    private readonly Regex _pattern;

    private MessageTemplate(string english, string shown)
    {
        var parts = Part.Matches(english);
        _prefix = english[..parts[0].Index];
        _suffix = english[(parts[^1].Index + parts[^1].Length)..];
        _shown = shown;
        HasSeparator = english.Contains(" · ", StringComparison.Ordinal);
        var pattern = new System.Text.StringBuilder("^");
        var at = 0;
        foreach (Match part in parts)
        {
            pattern.Append(Regex.Escape(english[at..part.Index])).Append("(?<p").Append(part.Groups[1].Value).Append(">.+?)");
            at = part.Index + part.Length;
        }
        pattern.Append(Regex.Escape(english[at..])).Append('$');
        _pattern = new Regex(pattern.ToString(), RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromMilliseconds(50));
    }

    public bool HasSeparator { get; }

    /// <summary>The most specific sentences come first, so "Saved {0}" never hides "Saved trigger rule '{0}'".</summary>
    public static IReadOnlyList<MessageTemplate> From(IReadOnlyDictionary<string, string> texts) =>
        texts.Where(pair => pair.Key.StartsWith("msg:", StringComparison.Ordinal) && Part.IsMatch(pair.Key))
            .OrderByDescending(pair => Part.Replace(pair.Key, "").Length)
            .Select(pair => new MessageTemplate(pair.Key[4..], pair.Value)).ToArray();

    public string? Apply(string text)
    {
        if (text.Length <= _prefix.Length + _suffix.Length ||
            !text.StartsWith(_prefix, StringComparison.Ordinal) || !text.EndsWith(_suffix, StringComparison.Ordinal)) return null;
        try
        {
            var match = _pattern.Match(text);
            return match.Success ? Part.Replace(_shown, part => match.Groups["p" + part.Groups[1].Value].Value) : null;
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }
}

/// <summary>XAML: <c>Content="{l:T 'Open trace…'}"</c>.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension(string text) : MarkupExtension
{
    [ConstructorArgument("text")]
    public string Text { get; set; } = text;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        if (serviceProvider?.GetService(typeof(IProvideValueTarget)) is IProvideValueTarget { TargetObject: DataGridColumn column })
            UiText.RememberHeader(column, Text);
        return UiText.Get(Text);
    }
}

/// <summary>Shows a computed summary in the chosen language; reports and logs keep the English text.</summary>
public sealed class SummaryTextConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string text ? UiText.Message(text) : value;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Shows the fixed choices of a drop-down list in the chosen language. Choices have their own keys, so a
/// signal or file name in a list is never translated by accident.</summary>
public sealed class ChoiceTextConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string text && UiText.Get("choice:" + text) is var shown && !shown.StartsWith("choice:", StringComparison.Ordinal)
            ? shown : value;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
