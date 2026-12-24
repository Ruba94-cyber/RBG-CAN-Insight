using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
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

    public static IReadOnlyList<string> Languages { get; } = ["English", "Italiano"];

    public static void Use(int languageIndex) =>
        _texts = languageIndex == 1 ? LoadItalian() : new Dictionary<string, string>();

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

    private static readonly ConditionalWeakTable<DataGridColumn, string> HeaderKeys = [];

    internal static void RememberHeader(DataGridColumn column, string english) => HeaderKeys.AddOrUpdate(column, english);

    /// <summary>The English header of a column: saved column layouts stay valid in every language.</summary>
    public static string HeaderKey(DataGridColumn column) =>
        HeaderKeys.TryGetValue(column, out var english) ? english : column.Header?.ToString() ?? string.Empty;

    public static IReadOnlyDictionary<string, string> LoadItalian()
    {
        using var stream = typeof(UiText).Assembly.GetManifestResourceStream("RbgCanInsight.it.json");
        return stream is null
            ? new Dictionary<string, string>()
            : JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? [];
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
        value is string text ? UiText.Summary(text) : value;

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
