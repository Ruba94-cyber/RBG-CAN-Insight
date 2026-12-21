using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.Analysis.Reports;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.App.Common;
using RbgCanInsight.Correlation;
using RbgCanInsight.Dbc;
using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using RbgCanInsight.TraceIO.Demo;
using RbgCanInsight.TraceIO.Doip;
using RbgCanInsight.TraceIO.Sessions;

namespace RbgCanInsight.App.ViewModels;

public sealed partial class MainViewModel
{
    private void RefreshStatisticsRows()
    {
        StatisticsRows.Clear();
        var rows = _statisticsScope == "Per logger"
            ? _sourceStatisticsRows ?? []
            : _combinedStatisticsRows;
        _allStatisticsRows = rows.ToList();
        foreach (var row in rows.Where(row => row.Matches(_statisticsSearchText)))
        {
            StatisticsRows.Add(row);
        }
    }

    /// <summary>Restore current full-identity presets, and old name-only presets only
    /// when the name resolves to exactly one DBC signal on one CAN interface.</summary>
    private PlotSeriesViewModel? FindSeriesBySavedKey(string key)
    {
        var exact = Signals.AllSeries.FirstOrDefault(series => series.Timeline.Key == key);
        if (exact is not null) return exact;
        var possibleLegacy = Signals.AllSeries.Where(series => series.Timeline.LegacyKey == key)
            .Take(2).ToArray();
        return possibleLegacy.Length == 1 ? possibleLegacy[0] : null;
    }

    private void RefreshWatchSignals(bool removeMissing = false)
    {
        if (removeMissing)
        {
            var validKeys = Signals.AllSeries.Select(series => series.Timeline.Key).ToHashSet();
            foreach (var stale in WatchSignals.Where(row => !validKeys.Contains(row.Series.Timeline.Key)).ToArray())
            {
                WatchSignals.Remove(stale);
            }
        }

        foreach (var row in WatchSignals)
        {
            row.Update(PlotCursorNanoseconds);
        }
    }

    private void BuildCompareRows(
        IReadOnlyList<MessageStatisticsRow> baseStats,
        IReadOnlyList<MessageStatisticsRow> compareStats)
    {
        CompareTraceRows.Clear();
        var byKey = baseStats.ToDictionary(row => (row.Channel, row.Identifier, row.IsExtended));
        var compareByKey = compareStats.ToDictionary(row => (row.Channel, row.Identifier, row.IsExtended));
        foreach (var key in byKey.Keys.Union(compareByKey.Keys).OrderBy(key => key.Channel).ThenBy(key => key.Identifier))
        {
            byKey.TryGetValue(key, out var left);
            compareByKey.TryGetValue(key, out var right);
            var identifier = key.Identifier.ToString(key.IsExtended ? "X8" : "X3", System.Globalization.CultureInfo.InvariantCulture) +
                             (key.IsExtended ? "x" : string.Empty);
            var leftCount = left?.FrameCount ?? 0;
            var rightCount = right?.FrameCount ?? 0;
            var status = (leftCount, rightCount) switch
            {
                (0, > 0) => "added",
                (> 0, 0) => "missing",
                _ when Math.Abs(rightCount - leftCount) > Math.Max(5, leftCount * 0.1) => "changed",
                _ => "similar"
            };
            CompareTraceRows.Add(new CompareTraceRow(
                key.Channel + 1,
                identifier,
                leftCount,
                rightCount,
                rightCount - leftCount,
                left is null ? "-" : FormatRate(left),
                right is null ? "-" : FormatRate(right),
                status));
        }
    }

    private void BuildSignalCompareRows(
        IReadOnlyList<SignalChangeReport> baseReports,
        IReadOnlyList<SignalChangeReport> compareReports)
    {
        CompareSignalRows.Clear();
        var leftByKey = baseReports
            .GroupBy(SignalCompareKey)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(report => report.SampleCount).First());
        var rightByKey = compareReports
            .GroupBy(SignalCompareKey)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(report => report.SampleCount).First());
        foreach (var key in leftByKey.Keys.Union(rightByKey.Keys).OrderBy(key => key.Message, StringComparer.OrdinalIgnoreCase).ThenBy(key => key.Signal, StringComparer.OrdinalIgnoreCase))
        {
            leftByKey.TryGetValue(key, out var left);
            rightByKey.TryGetValue(key, out var right);
            var leftLast = left is null || left.SampleCount == 0 ? (double?)null : left.LastValue;
            var rightLast = right is null || right.SampleCount == 0 ? (double?)null : right.LastValue;
            var status = (left?.SampleCount ?? 0, right?.SampleCount ?? 0) switch
            {
                (0, > 0) => "added",
                (> 0, 0) => "missing",
                _ when leftLast is not null && rightLast is not null && Math.Abs(leftLast.Value - rightLast.Value) > 1e-9 => "value changed",
                _ when Math.Abs((left?.ChangeCount ?? 0) - (right?.ChangeCount ?? 0)) > Math.Max(3, (left?.ChangeCount ?? 0) * 0.1) => "activity changed",
                _ => "similar"
            };
            var report = left ?? right!;
            CompareSignalRows.Add(new CompareSignalRow(
                $"{report.Timeline.Message.Transmitter} · CAN {(report.Timeline.Channel >= 0 ? report.Timeline.Channel + 1 : 0)}",
                report.MessageName,
                report.SignalName,
                report.Unit,
                left?.SampleCount ?? 0,
                right?.SampleCount ?? 0,
                FormatSignalValue(leftLast, report.Unit),
                FormatSignalValue(rightLast, report.Unit),
                leftLast is not null && rightLast is not null ? FormatSignalValue(rightLast.Value - leftLast.Value, report.Unit) : "-",
                FormatRange(left),
                FormatRange(right),
                status,
                left,
                right));
        }
    }

    private static (string Database, int Channel, uint Identifier, bool Extended, string Message, string Signal)
        SignalCompareKey(SignalChangeReport report) =>
        (report.Timeline.DatabaseName, report.Timeline.Channel, report.Identifier,
            report.Timeline.Message.IsExtended, report.MessageName, report.SignalName);

    private static string FormatRange(SignalChangeReport? report) =>
        report is null || report.SampleCount == 0
            ? "-"
            : $"{report.MinValue:G6}..{report.MaxValue:G6}";

    private static string FormatSignalValue(double? value, string unit) =>
        value is null
            ? "-"
            : value.Value.ToString("G6", System.Globalization.CultureInfo.InvariantCulture) +
              (string.IsNullOrWhiteSpace(unit) ? string.Empty : " " + unit);

    private static string FormatRate(MessageStatisticsRow row) =>
        row.FrameCount < 2 || row.AveragePeriodMilliseconds <= 0
            ? "-"
            : (1000d / row.AveragePeriodMilliseconds).ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + " Hz";

}
