using System;
using System.Globalization;

namespace FastRestore.Core.Backups;

/// <summary>The version the backup driver read must be the restore point chosen.</summary>
public static class VersionCheck
{
    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(2);

    /// <param name="read">The driver's <c>ARPEMSBACKUP:backup_finish_date</c>; null when it does not say.</param>
    /// <returns>Why the version read is not the point chosen; null when it is, or when the driver does not say.</returns>
    public static string? Problem(string? read, RestorePoint point)
    {
        if (string.IsNullOrWhiteSpace(read)) return null;
        if (!DateTime.TryParse(read, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out DateTime finish)) return null;
        bool same = (finish - point.FinishDate).Duration() <= Tolerance || (finish.ToLocalTime() - point.FinishDate).Duration() <= Tolerance;
        return same ? null : $"The backup files hold the version of {read}, not the one chosen ({point.FinishDate:yyyy-MM-dd HH:mm:ss}): nothing can be restored from them.";
    }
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
