using System;
using System.Globalization;

namespace FastRestore.Core.Backups;

/// <summary>The version the backup driver read must be the restore point chosen.</summary>
public static class VersionCheck
{
    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(2);

    /// <param name="read">The driver's <c>ARPEMSBACKUP:backup_finish_date</c>; null when it does not say.</param>
    /// <param name="appliedLsn">Log backups applied: the driver's <c>ARPEMSBACKUP:log_applied_lsn</c>, the last log record
    /// it read (<c>0000002E:00000192:0001</c>); null when it does not say.</param>
    /// <returns>Why the version read is not the point chosen; null when it is, or when the driver does not say.</returns>
    public static string? Problem(string? read, RestorePoint point, string? appliedLsn = null)
    {
        // Log backups applied: the driver names the full or differential backup it read, then the LSN its log is applied to.
        if (point.Kind == RestorePointKind.Log)
        {
            if (point.Base is not null && Finish(read) is DateTime baseRead && !Same(baseRead, point.Base.FinishDate))
                return $"The backup files hold the version of {read}, not the {(point.Base.Kind == RestorePointKind.Differential ? "differential" : "full")} backup the log backups " +
                       $"are applied to ({point.Base.FinishDate:yyyy-MM-dd HH:mm:ss}): nothing can be restored from them.";
            return LogProblem(appliedLsn, point);
        }

        return Finish(read) is DateTime finish && !Same(finish, point.FinishDate)
            ? $"The backup files hold the version of {read}, not the one chosen ({point.FinishDate:yyyy-MM-dd HH:mm:ss}): nothing can be restored from them."
            : null;
    }

    /// <summary>
    /// The last log record read must be one of the log backup chosen: msdb's <c>first_lsn</c> is its first record, and
    /// <c>last_lsn</c> the record after its last. Past it, the files hold later log backups that were applied too (log
    /// backups appended to one file); before it, the log backup chosen was not applied.
    /// </summary>
    private static string? LogProblem(string? appliedLsn, RestorePoint point)
    {
        if (BackupFileSets.HexLsn(appliedLsn) is not decimal applied || point.Set.LastLsn is not decimal last) return null;
        if (applied >= last)
            return $"The log was applied up to {appliedLsn}, past the end of the log backup chosen ({point.FinishDate:yyyy-MM-dd HH:mm:ss}): " +
                   "its files hold later log backups. Nothing can be restored from them at that time.";
        if (point.Set.FirstLsn is decimal first && first < last && applied < first)
            return $"The log was applied up to {appliedLsn} only, before the log backup chosen ({point.FinishDate:yyyy-MM-dd HH:mm:ss}): nothing can be restored from the files at that time.";
        return null;
    }

    private static DateTime? Finish(string? read) =>
        !string.IsNullOrWhiteSpace(read) && DateTime.TryParse(read, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out DateTime finish) ? finish : null;

    private static bool Same(DateTime read, DateTime expected) =>
        (read - expected).Duration() <= Tolerance || (read.ToLocalTime() - expected).Duration() <= Tolerance;
}

public static class SqlServerVersions
{
    /// <summary><c>16.0.4135</c> → <c>SQL Server 2022 (16.0.4135)</c>.</summary>
    public static string Describe(string version)
    {
        string major = version.Split('.')[0];
        string? product = major switch
        {
            "17" => "SQL Server 2025",
            "16" => "SQL Server 2022",
            "15" => "SQL Server 2019",
            "14" => "SQL Server 2017",
            "13" => "SQL Server 2016",
            "12" => "SQL Server 2014",
            "11" => "SQL Server 2012",
            _ => null,
        };
        return product is null ? version : $"{product} ({version})";
    }
}
