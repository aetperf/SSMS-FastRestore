using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace FastRestore.Core.Restore;

public enum TableRestoreState
{
    Done,
    Failed,
    Cancelled,
}

/// <summary>How the restore of one table went, for the summary.</summary>
public sealed class TableRestoreResult
{
    /// <summary>The table of the backup: <c>dbo.part</c>.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>Where it was restored: <c>[tpch_100].[restore].[part_restore_20261122]</c>.</summary>
    public string Target { get; set; } = string.Empty;

    public TableRestoreState State { get; set; }

    /// <summary>The rows loaded (FastTransfer's total, else the backup statistics); null when unknown.</summary>
    public long? Rows { get; set; }

    /// <summary>
    /// The size of the table's data in the backup (data pages × 8 KB); null without statistics. Not the bytes
    /// FastTransfer moved, which it does not report.
    /// </summary>
    public long? DataBytes { get; set; }

    /// <summary>From the start of this table (the table creation included) to its end.</summary>
    public TimeSpan Elapsed { get; set; }

    public string? Error { get; set; }
}

/// <summary>
/// The summary of a restore: durations, rows, backup data and throughputs, as one status line per table, one line of
/// totals, and a markdown text (padded so that it also reads as plain text in the Output window).
/// </summary>
public static class RestoreSummary
{
    /// <summary><c>850 ms</c>, <c>4.3 s</c>, <c>42 s</c>, <c>2 min 05 s</c>, <c>1 h 07 min</c>.</summary>
    public static string Duration(TimeSpan span)
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        if (span.TotalSeconds < 1) return $"{(int)span.TotalMilliseconds} ms";
        if (span.TotalSeconds < 10) return span.TotalSeconds.ToString("0.0", culture) + " s";
        if (span.TotalMinutes < 1) return $"{(int)span.TotalSeconds} s";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes} min {span.Seconds:00} s";
        return $"{(int)span.TotalHours} h {span.Minutes:00} min";
    }

    /// <summary>A short count: <c>950</c>, <c>20.5K</c>, <c>1.8M</c>, <c>2.1G</c>.</summary>
    public static string Count(double count)
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        if (count >= 1e9) return (count / 1e9).ToString("0.#", culture) + "G";
        if (count >= 1e6) return (count / 1e6).ToString("0.#", culture) + "M";
        if (count >= 1e4) return (count / 1e3).ToString("0.#", culture) + "K";
        return Math.Round(count).ToString("N0", culture);
    }

    /// <summary><c>1.8M rows/s</c>; null when the rows or the time are unknown.</summary>
    public static string? RowsPerSecond(long? rows, TimeSpan elapsed) =>
        rows is long n && elapsed.TotalSeconds > 0 ? Count(n / elapsed.TotalSeconds) + " rows/s" : null;

    /// <summary><c>98.0 MB/s</c> of backup data; null when the size or the time are unknown.</summary>
    public static string? BytesPerSecond(long? bytes, TimeSpan elapsed) =>
        bytes is long b && elapsed.TotalSeconds > 0 ? Sizes.Bytes((long)(b / elapsed.TotalSeconds)) + "/s" : null;

    /// <summary>
    /// The status of a table restored: <c>✔ 20,000,000 rows restored · 11.2 s · 1.8M rows/s · ≈ 98.0 MB/s</c>;
    /// <paramref name="note"/> (<c>, clustered columnstore</c>) follows "restored".
    /// </summary>
    public static string Restored(TableRestoreResult result, string? note = null) =>
        "✔ " + (result.Rows is long rows ? rows.ToString("N0", CultureInfo.CurrentCulture) + " rows restored" : "Restored") + note + " · " + Timing(result);

    /// <summary>The time of a table and its throughputs: <c>11.2 s · 1.8M rows/s · ≈ 98.0 MB/s</c>.</summary>
    public static string Timing(TableRestoreResult result)
    {
        var parts = new List<string> { Duration(result.Elapsed) };
        if (RowsPerSecond(result.Rows, result.Elapsed) is string rowRate) parts.Add(rowRate);
        if (BytesPerSecond(result.DataBytes, result.Elapsed) is string byteRate) parts.Add("≈ " + byteRate);
        return string.Join(" · ", parts);
    }

    /// <summary>
    /// The totals of a run: <c>8 of 8 tables restored in 2 min 13 s · 86,600,000 rows · backup data ≈ 12.3 GB ·
    /// 650K rows/s · ≈ 95.0 MB/s</c>; the rates are over the whole run (tables restored side by side).
    /// </summary>
    public static string Totals(IReadOnlyCollection<TableRestoreResult> results, TimeSpan elapsed)
    {
        List<TableRestoreResult> done = results.Where(r => r.State == TableRestoreState.Done).ToList();
        int failed = results.Count(r => r.State == TableRestoreState.Failed);
        int cancelled = results.Count(r => r.State == TableRestoreState.Cancelled);
        var problems = new List<string>();
        if (failed > 0) problems.Add($"{failed} failed");
        if (cancelled > 0) problems.Add($"{cancelled} cancelled");

        var parts = new List<string>
        {
            $"{done.Count} of {results.Count} {(results.Count == 1 ? "table" : "tables")} restored" +
            (problems.Count > 0 ? " (" + string.Join(", ", problems) + ")" : string.Empty) + " in " + Duration(elapsed),
        };
        long? rows = done.Count > 0 && done.All(r => r.Rows is not null) ? done.Sum(r => r.Rows!.Value) : null;
        long? bytes = done.Any(r => r.DataBytes is not null) ? done.Sum(r => r.DataBytes ?? 0) : null;
        if (rows is long n) parts.Add(n.ToString("N0", CultureInfo.CurrentCulture) + " rows");
        if (bytes is long b) parts.Add("backup data ≈ " + Sizes.Bytes(b));
        if (RowsPerSecond(rows, elapsed) is string rowRate) parts.Add(rowRate);
        if (BytesPerSecond(bytes, elapsed) is string byteRate) parts.Add("≈ " + byteRate);
        return string.Join(" · ", parts);
    }

    /// <summary>
    /// The summary to paste in a ticket or a mail, and to write in Output › FastRestore: a heading, context lines, the
    /// totals, a table (one row per table) and the errors.
    /// </summary>
    public static string Markdown(string heading, IEnumerable<string> context, IReadOnlyList<TableRestoreResult> results, TimeSpan elapsed)
    {
        var text = new StringBuilder();
        text.Append("### ").AppendLine(heading).AppendLine();
        foreach (string line in context) text.Append("- ").AppendLine(line);
        text.Append("- ").AppendLine(Totals(results, elapsed));
        text.AppendLine();

        CultureInfo culture = CultureInfo.CurrentCulture;
        bool sizes = results.Any(r => r.DataBytes is not null);
        var header = new List<string> { "Table", "Target", "Result", "Rows", "Time", "Rows/s" };
        if (sizes)
        {
            header.Insert(4, "Backup data");
            header.Add("≈ MB/s");
        }

        var rows = new List<string[]> { header.ToArray() };
        foreach (TableRestoreResult r in results)
        {
            bool done = r.State == TableRestoreState.Done;
            var cells = new List<string>
            {
                Cell(r.Source),
                Cell(r.Target),
                r.State switch { TableRestoreState.Done => "✔", TableRestoreState.Failed => "✖ failed", _ => "cancelled" },
                done && r.Rows is long n ? n.ToString("N0", culture) : string.Empty,
                Duration(r.Elapsed),
                done ? RowsPerSecond(r.Rows, r.Elapsed)?.Replace(" rows/s", string.Empty) ?? string.Empty : string.Empty,
            };
            if (sizes)
            {
                cells.Insert(4, done && r.DataBytes is long b ? Sizes.Bytes(b) : string.Empty);
                double? megabytes = done && r.DataBytes is long d && r.Elapsed.TotalSeconds > 0 ? d / r.Elapsed.TotalSeconds / (1024 * 1024) : null;
                cells.Add(megabytes is double mb ? mb.ToString(mb >= 10 ? "N0" : "N1", culture) : string.Empty);
            }

            rows.Add(cells.ToArray());
        }

        // Rows, sizes, times and rates are right-aligned.
        int columns = header.Count;
        bool[] right = header.Select(h => h is not ("Table" or "Target" or "Result")).ToArray();
        int[] widths = Enumerable.Range(0, columns).Select(c => Math.Max(3, rows.Max(row => row[c].Length))).ToArray();
        string Line(string[] cells) =>
            "| " + string.Join(" | ", cells.Select((cell, c) => right[c] ? cell.PadLeft(widths[c]) : cell.PadRight(widths[c]))) + " |";
        text.AppendLine(Line(rows[0]));
        text.AppendLine("|" + string.Join("|", widths.Select((w, c) => right[c] ? new string('-', w + 1) + ":" : new string('-', w + 2))) + "|");
        foreach (string[] row in rows.Skip(1)) text.AppendLine(Line(row));

        List<TableRestoreResult> errors = results.Where(r => r.State == TableRestoreState.Failed && !string.IsNullOrWhiteSpace(r.Error)).ToList();
        if (errors.Count > 0)
        {
            text.AppendLine().AppendLine("Errors:");
            foreach (TableRestoreResult r in errors) text.Append("- ").Append(r.Source).Append(": ").AppendLine(OneLine(r.Error!));
        }

        if (sizes) text.AppendLine().AppendLine("Backup data: the size of the tables' data in the backup (data pages), not the bytes FastTransfer moved.");
        return text.ToString();
    }

    private static string Cell(string text) => OneLine(text).Replace("|", "\\|");

    private static string OneLine(string text) => string.Join(" ", text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)).Trim();
}
