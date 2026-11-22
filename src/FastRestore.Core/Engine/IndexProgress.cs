using System;
using System.Globalization;
using System.Runtime.Serialization;

namespace FastRestore.Core.Engine;

/// <summary>
/// Progress of the first open of a backup (ArpeMSBackup 0.4.0+, <c>adbc.arpemsbackup.progress</c> polled during
/// <c>DatabaseInit</c>). FastRestore.Engine writes one line <c>progress {json}</c> on stderr per poll.
/// </summary>
[DataContract]
public sealed class IndexProgress
{
    public const string LinePrefix = "progress ";

    /// <summary><c>waiting</c> (another open of the same files), <c>indexing</c>, <c>catalog</c>, <c>ready</c>.</summary>
    [DataMember(Name = "phase", Order = 0)] public string Phase { get; set; } = string.Empty;

    [DataMember(Name = "bytes_done", Order = 1)] public long BytesDone { get; set; }

    [DataMember(Name = "bytes_total", Order = 2)] public long BytesTotal { get; set; }

    [DataMember(Name = "files_done", Order = 3)] public int FilesDone { get; set; }

    [DataMember(Name = "files_total", Order = 4)] public int FilesTotal { get; set; }

    /// <summary>0..1 while indexing with a known total; null otherwise.</summary>
    public double? Fraction => Phase is "indexing" or "waiting" && BytesTotal > 0 ? Math.Min(1, (double)BytesDone / BytesTotal) : null;

    /// <summary>The line FastRestore.Engine writes, or the progress it holds; null for any other line.</summary>
    public static IndexProgress? TryParse(string? line)
    {
        if (line is null || !line.StartsWith(LinePrefix, StringComparison.Ordinal)) return null;
        try
        {
            return Json.Read<IndexProgress>(line.Substring(LinePrefix.Length));
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static string ToLine(string json) => LinePrefix + json;

    /// <summary>What the progress says, with the time left estimated from <paramref name="elapsed"/>.</summary>
    public string Describe(TimeSpan elapsed)
    {
        string files = FilesTotal > 1 ? $", file {Math.Min(FilesDone + 1, FilesTotal)} of {FilesTotal}" : string.Empty;
        switch (Phase)
        {
            case "indexing":
            case "waiting":
                string head = Phase == "waiting" ? "Waiting for another read of the same backup" : "Indexing the backup (first read only)";
                if (BytesTotal <= 0) return head + "...";
                string done = $"{Restore.Sizes.Bytes(BytesDone)} of {Restore.Sizes.Bytes(BytesTotal)}{files}";
                string left = Fraction is double f && f > 0.02 && elapsed.TotalSeconds > 3 ? ", about " + Duration(TimeSpan.FromSeconds(elapsed.TotalSeconds * (1 - f) / f)) + " left" : string.Empty;
                string speed = Speed(elapsed) is string s ? " · " + s : string.Empty;
                return $"{head}: {done}{speed}{left}";
            case "catalog":
                return "Reading the catalog of the backup...";
            case "ready":
                return "Backup indexed.";
            default:
                return "Opening the backup...";
        }
    }

    /// <summary>Bytes indexed per second, <c>1.2 GB/s</c> (binary GB, as the sizes shown); null before a second.</summary>
    public string? Speed(TimeSpan elapsed)
    {
        if (elapsed.TotalSeconds < 1 || BytesDone <= 0) return null;
        double gigabytesPerSecond = BytesDone / elapsed.TotalSeconds / (1024d * 1024 * 1024);
        return gigabytesPerSecond.ToString("0.0", CultureInfo.CurrentCulture) + " GB/s";
    }

    private static string Duration(TimeSpan span) =>
        span.TotalHours >= 1 ? $"{(int)span.TotalHours} h {span.Minutes:00} min" :
        span.TotalMinutes >= 1 ? $"{(int)span.TotalMinutes} min {span.Seconds:00} s" :
        $"{Math.Max(1, (int)span.TotalSeconds)} s";
}
