using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace FastRestore.Core.FastTransfer;

/// <summary>
/// The totals FastTransfer prints at the end of a load (<c>INF Total rows : 20000000</c>,
/// <c>INF Transfer time : Elapsed=10963 ms</c>), read from its output lines as they arrive.
/// </summary>
/// <remarks>Thread-safe: FastTransfer's standard output and error arrive on pool threads.</remarks>
public sealed class FastTransferTotals
{
    private static readonly Regex RowsLine = new(@"\bTotal rows\s*:\s*(\d+)\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex TransferLine = new(@"\bTransfer time\s*:\s*Elapsed=(\d+)\s*ms\b", RegexOptions.CultureInvariant);
    private readonly object _gate = new();
    private long? _rows;
    private TimeSpan? _transferTime;

    /// <summary>The rows FastTransfer loaded; null until it printed them.</summary>
    public long? Rows
    {
        get
        {
            lock (_gate) return _rows;
        }
    }

    /// <summary>FastTransfer's own transfer time (without its start and the table creation); null until it printed it.</summary>
    public TimeSpan? TransferTime
    {
        get
        {
            lock (_gate) return _transferTime;
        }
    }

    public void Observe(string? line)
    {
        if (line is null) return;
        if (line.IndexOf("Total rows", StringComparison.Ordinal) >= 0 && RowsLine.Match(line) is { Success: true } rows &&
            long.TryParse(rows.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long count))
        {
            lock (_gate) _rows = count;
        }
        else if (line.IndexOf("Transfer time", StringComparison.Ordinal) >= 0 && TransferLine.Match(line) is { Success: true } time &&
                 long.TryParse(time.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long ms))
        {
            lock (_gate) _transferTime = TimeSpan.FromMilliseconds(ms);
        }
    }
}
