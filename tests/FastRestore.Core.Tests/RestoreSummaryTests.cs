using System;
using System.Globalization;
using System.Linq;
using FastRestore.Core.FastTransfer;
using FastRestore.Core.Restore;
using Xunit;

namespace FastRestore.Core.Tests;

public class RestoreSummaryTests
{
    public RestoreSummaryTests() => CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

    [Fact]
    public void Totals_are_read_from_FastTransfer_lines()
    {
        var totals = new FastTransferTotals();
        totals.Observe("18:33:00 INF Completed Pages Load sub-process 7 (slice 7 of 8) : 2616905 rows x 9 columns in 9738 ms");
        Assert.Null(totals.Rows);
        totals.Observe("18:33:01 INF Total rows : 20000000");
        totals.Observe("18:33:01 INF Total columns : 9");
        totals.Observe("18:33:01 INF Rows Throughput : 1824184 rows/s");
        totals.Observe("18:33:01 INF Transfer time : Elapsed=10963 ms");
        totals.Observe("18:33:01 INF Total time : Elapsed=11207 ms");
        totals.Observe(null);
        Assert.Equal(20_000_000, totals.Rows);
        Assert.Equal(TimeSpan.FromMilliseconds(10963), totals.TransferTime);
    }

    [Theory]
    [InlineData(850, "850 ms")]
    [InlineData(4_340, "4.3 s")]
    [InlineData(42_900, "42 s")]
    [InlineData(125_000, "2 min 05 s")]
    [InlineData(4_020_000, "1 h 07 min")]
    public void Durations(int milliseconds, string expected) => Assert.Equal(expected, RestoreSummary.Duration(TimeSpan.FromMilliseconds(milliseconds)));

    [Theory]
    [InlineData(950, "950")]
    [InlineData(20_480, "20.5K")]
    [InlineData(1_824_184, "1.8M")]
    [InlineData(2_100_000_000, "2.1G")]
    public void Counts(double count, string expected) => Assert.Equal(expected, RestoreSummary.Count(count));

    private static TableRestoreResult Part() => new()
    {
        Source = "dbo.part",
        Target = "[tpch_100].[restore].[part_restore_20261122]",
        State = TableRestoreState.Done,
        Rows = 20_000_000,
        DataBytes = 1024L * 1024 * 1024,
        Elapsed = TimeSpan.FromSeconds(10),
    };

    [Fact]
    public void A_table_restored_shows_its_time_and_throughputs()
    {
        Assert.Equal("✔ 20,000,000 rows restored · 10 s · 2M rows/s · ≈ 102 MB/s", RestoreSummary.Restored(Part()));
        Assert.Equal("✔ 20,000,000 rows restored, clustered columnstore · 10 s · 2M rows/s · ≈ 102 MB/s", RestoreSummary.Restored(Part(), ", clustered columnstore"));

        // Without statistics: no size, no MB/s.
        TableRestoreResult noStats = Part();
        noStats.DataBytes = null;
        noStats.Rows = null;
        Assert.Equal("✔ Restored · 10 s", RestoreSummary.Restored(noStats));
    }

    [Fact]
    public void Totals_count_the_tables_restored_and_rate_over_the_whole_run()
    {
        TableRestoreResult failed = new() { Source = "dbo.orders", State = TableRestoreState.Failed, Error = "FastTransfer failed (exit code 1).", DataBytes = 5_000_000_000, Elapsed = TimeSpan.FromSeconds(3) };
        TableRestoreResult cancelled = new() { Source = "dbo.lineitem", State = TableRestoreState.Cancelled };
        string totals = RestoreSummary.Totals(new[] { Part(), failed, cancelled }, TimeSpan.FromSeconds(20));

        // The failed table's rows and size are not counted.
        Assert.Equal("1 of 3 tables restored (1 failed, 1 cancelled) in 20 s · 20,000,000 rows · backup data ≈ 1.00 GB · 1M rows/s · ≈ 51.2 MB/s", totals);
        Assert.Equal("1 of 1 table restored in 10 s · 20,000,000 rows · backup data ≈ 1.00 GB · 2M rows/s · ≈ 102 MB/s", RestoreSummary.Totals(new[] { Part() }, TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void Markdown_is_a_padded_table_with_the_errors_after_it()
    {
        TableRestoreResult failed = new() { Source = "dbo.orders", Target = "[tpch_100].[restore].[orders|x]", State = TableRestoreState.Failed, Error = "FastTransfer failed\r\n(exit code 1).", Elapsed = TimeSpan.FromSeconds(3) };
        string text = RestoreSummary.Markdown("FastRestore: 2 table(s) of tpch_100", new[] { "Into: localhost / tpch_100" }, new[] { Part(), failed }, TimeSpan.FromSeconds(12));
        string[] lines = text.Split(new[] { Environment.NewLine }, StringSplitOptions.None);

        Assert.Equal("### FastRestore: 2 table(s) of tpch_100", lines[0]);
        Assert.Contains("- Into: localhost / tpch_100", lines);
        Assert.Contains(lines, l => l.StartsWith("- 1 of 2 tables restored (1 failed) in 12 s", StringComparison.Ordinal));

        string[] table = lines.Where(l => l.StartsWith("|", StringComparison.Ordinal)).ToArray();
        Assert.Equal(4, table.Length);
        Assert.All(table, l => Assert.Equal(table[0].Length, l.Length));
        Assert.Matches(@"^\| Table +\| Target +\| Result +\| +Rows \| Backup data \| +Time \| Rows/s \| ≈ MB/s \|$", table[0]);
        Assert.Matches(@"^\|-+\|-+\|-+\|-+:\|-+:\|-+:\|-+:\|-+:\|$", table[1]);
        Assert.Contains("| 20,000,000 |", table[2]);
        Assert.Contains("|     1.00 GB |", table[2]);
        Assert.EndsWith("|    102 |", table[2]);
        Assert.Contains(@"orders\|x", table[3]);
        Assert.Contains("| ✖ failed |", table[3]);

        Assert.Contains("- dbo.orders: FastTransfer failed (exit code 1).", lines);
        Assert.Contains(lines, l => l.StartsWith("Backup data: the size of the tables' data in the backup", StringComparison.Ordinal));
    }

    [Fact]
    public void Markdown_rates_below_10_MB_per_second_keep_a_decimal()
    {
        TableRestoreResult small = Part();
        small.DataBytes = 3 * 1024 * 1024;
        string text = RestoreSummary.Markdown("FastRestore", Array.Empty<string>(), new[] { small }, small.Elapsed);
        Assert.Contains("|    0.3 |", text);
    }

    [Fact]
    public void Markdown_without_statistics_has_no_size_columns()
    {
        TableRestoreResult one = Part();
        one.DataBytes = null;
        string text = RestoreSummary.Markdown("FastRestore", Array.Empty<string>(), new[] { one }, one.Elapsed);
        Assert.DoesNotContain("Backup data", text);
        Assert.DoesNotContain("MB/s", text);
        Assert.Contains("| Rows/s |", text);
        Assert.Contains("|     2M |", text);
    }
}
