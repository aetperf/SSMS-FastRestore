using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FastRestore.Core.Backups;
using FastRestore.Core.Engine;
using FastRestore.Core.FastTransfer;
using Microsoft.Data.SqlClient;
using Xunit;
using Xunit.Abstractions;

namespace FastRestore.Core.Tests;

/// <summary>A test against a real SQL Server, named in FASTRESTORE_TEST_SERVER (Windows authentication); skipped otherwise.</summary>
public sealed class SqlServerFactAttribute : FactAttribute
{
    public const string Variable = "FASTRESTORE_TEST_SERVER";

    public SqlServerFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Variable)))
            Skip = $"No test SQL Server (set {Variable}, e.g. localhost\\SS2025).";
    }
}

/// <summary>Runs the history queries and the planner on every database of a real msdb, with the files on this disk.</summary>
public sealed class MsdbIntegrationTests
{
    private readonly ITestOutputHelper _output;

    public MsdbIntegrationTests(ITestOutputHelper output) => _output = output;

    [SqlServerFact]
    public void Plans_every_database_of_msdb()
    {
        string server = Environment.GetEnvironmentVariable(SqlServerFactAttribute.Variable)!;
        using var connection = new SqlConnection($"Server={server};Integrated Security=true;TrustServerCertificate=true;Database=msdb;Application Name=FastRestore tests");
        connection.Open();

        var databases = new List<string>();
        using (var command = new SqlCommand("SELECT DISTINCT database_name FROM msdb.dbo.backupset WHERE type IN ('D','I') ORDER BY 1;", connection))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read()) databases.Add(reader.GetString(0));
        }

        foreach (string database in databases)
        {
            var sets = Query(connection, BackupHistoryQuery.Sets, database, BackupHistoryReader.ReadSet);
            var families = Query(connection, BackupHistoryQuery.Families, database, BackupHistoryReader.ReadFamily);
            var current = Query(connection, BackupHistoryQuery.CurrentDatabase, database, BackupHistoryReader.ReadCurrentDatabase).FirstOrDefault();

            var points = RestorePointPlanner.Plan(sets, families, State, database, current.Guid, current.Tde);
            Assert.Equal(sets.Count(s => (s.IsFull || s.IsDifferential) && s.DatabaseName.Equals(database, StringComparison.OrdinalIgnoreCase)), points.Count);

            foreach (RestorePoint point in points.Where(p => p.IsRestorable))
            {
                Assert.NotNull(point.Directory);
                Assert.All(point.Files, f => Assert.True(File.Exists(f), f));
                Assert.False(string.IsNullOrEmpty(point.Set.SoftwareVersion));
                Assert.NotNull(point.Set.StartDate);

                using var command = new SqlCommand(BackupHistoryQuery.Files, connection);
                command.Parameters.AddWithValue("@set", point.Set.SetId);
                using var reader = command.ExecuteReader();
                var files = new List<DatabaseFileRecord>();
                while (reader.Read()) files.Add(BackupHistoryReader.ReadFile(reader));
                Assert.Contains(files, f => f.FileType == 'D');
            }

            string reasons = string.Join(", ", points.Where(p => !p.IsRestorable).GroupBy(p => p.Reason).Select(g => $"{g.Key} {g.Count()}"));
            _output.WriteLine($"{database}: {points.Count} point(s), {points.Count(p => p.IsRestorable)} restorable{(reasons.Length > 0 ? "; " + reasons : string.Empty)}");
            foreach (RestorePoint point in points.Where(p => p.IsRestorable))
                _output.WriteLine($"   {point.FinishDate:yyyy-MM-dd HH:mm:ss} {point.Kind}: {string.Join(" + ", point.Files.Select(Path.GetFileName))}");
        }
    }

    /// <summary>
    /// With the log backups: one point per log backup, the restorable ones with a chain whose LSNs follow one another.
    /// With FASTRESTORE_TEST_FASTTRANSFER (a FastTransfer.exe 1.1.5 or later, its license next to it) and the engine built,
    /// each restorable log point is also read by the backup driver with the log applied: the driver must take the chain,
    /// and say it applied the log up to the log backup chosen. What it refuses by name (a transaction still open at the
    /// end of the log...) is listed, not failed.
    /// </summary>
    [SqlServerFact]
    public void Plans_the_log_backups_of_every_database_of_msdb()
    {
        Func<RestorePoint, TablesResult>? read = DriverRead();
        int readOk = 0, refused = 0;
        string server = Environment.GetEnvironmentVariable(SqlServerFactAttribute.Variable)!;
        using var connection = new SqlConnection($"Server={server};Integrated Security=true;TrustServerCertificate=true;Database=msdb;Application Name=FastRestore tests");
        connection.Open();

        var databases = new List<string>();
        using (var command = new SqlCommand("SELECT DISTINCT database_name FROM msdb.dbo.backupset WHERE type = 'L' ORDER BY 1;", connection))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read()) databases.Add(reader.GetString(0));
        }

        foreach (string database in databases)
        {
            var sets = Query(connection, BackupHistoryQuery.SetsWithLogs, database, BackupHistoryReader.ReadSet);
            var families = Query(connection, BackupHistoryQuery.FamiliesWithLogs, database, BackupHistoryReader.ReadFamily);
            var current = Query(connection, BackupHistoryQuery.CurrentDatabase, database, BackupHistoryReader.ReadCurrentDatabase).FirstOrDefault();

            var points = RestorePointPlanner.Plan(sets, families, State, database, current.Guid, current.Tde, withLogs: true);
            var logs = points.Where(p => p.Kind == RestorePointKind.Log).ToList();
            Assert.Equal(sets.Count(s => s.IsLog && s.DatabaseName.Equals(database, StringComparison.OrdinalIgnoreCase)), logs.Count);
            Assert.All(sets.Where(s => s.IsLog), s => Assert.True(s.FirstLsn is not null && s.LastLsn is not null, s.ToString()));

            foreach (RestorePoint point in logs.Where(p => p.IsRestorable))
            {
                Assert.NotNull(point.Base);
                Assert.True(point.Base!.IsRestorable);
                Assert.All(point.Files, f => Assert.True(File.Exists(f), f));
                decimal at = point.Base.Set.LastLsn!.Value;
                foreach (BackupSetRecord log in point.LogSets)
                {
                    Assert.True(log.FirstLsn <= at && log.LastLsn > at, $"{log}: {log.FirstLsn} to {log.LastLsn} after {at}");
                    at = log.LastLsn!.Value;
                }

                Assert.Same(point.Set, point.LogSets[point.LogCount - 1]);
            }

            string reasons = string.Join(", ", logs.Where(p => !p.IsRestorable).GroupBy(p => p.Reason).Select(g => $"{g.Key} {g.Count()}"));
            _output.WriteLine($"{database}: {logs.Count} log backup(s), {logs.Count(p => p.IsRestorable)} restorable{(reasons.Length > 0 ? "; " + reasons : string.Empty)}");
            foreach (RestorePoint point in logs.Where(p => p.IsRestorable))
            {
                _output.WriteLine($"   {point.FinishDate:yyyy-MM-dd HH:mm:ss} {point.Base!.Kind} of {point.Base.FinishDate:HH:mm:ss} + {point.LogCount} log: {string.Join(" + ", point.Files.Select(Path.GetFileName))}");
                if (read is null) continue;

                TablesResult result = read(point);
                if (result.Ok)
                {
                    Assert.NotNull(result.LogAppliedLsn);
                    Assert.Null(VersionCheck.Problem(result.BackupFinishDate, point, result.LogAppliedLsn));
                    readOk++;
                }
                else
                {
                    // The planner's chain is the driver's: never a log backup missing in between, never an old driver.
                    Assert.False(result.LogNotApplied, result.Error);
                    Assert.DoesNotContain("do not follow one another", result.Error);
                    _output.WriteLine($"      refused by the driver: {result.Error}");
                    refused++;
                }
            }

            // A log backup followed by another in its file: the driver applies both, and the check of the LSN says so.
            foreach (RestorePoint point in logs.Where(p => read is not null && p.Reason == NotRestorableReason.LaterLogBackupInSameFile))
            {
                TablesResult result = read!(point);
                if (result.Ok) Assert.Contains("past the end of the log backup chosen", VersionCheck.Problem(result.BackupFinishDate, point, result.LogAppliedLsn));
            }
        }

        if (read is not null) _output.WriteLine($"Driver: {readOk} log point(s) read with the log applied up to the log backup chosen, {refused} refused by name.");
    }

    /// <summary>Reads the tables of a log point with the engine and the driver of FASTRESTORE_TEST_FASTTRANSFER; null without it.</summary>
    private Func<RestorePoint, TablesResult>? DriverRead()
    {
        string? fastTransfer = Environment.GetEnvironmentVariable("FASTRESTORE_TEST_FASTTRANSFER");
        if (string.IsNullOrEmpty(fastTransfer)) return null;

        // bin\<configuration>\net10.0 of the tests: the engine of the same configuration.
        var bin = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        string engine = Path.Combine(bin.Parent!.Parent!.Parent!.Parent!.Parent!.FullName, "src", "FastRestore.Engine", "bin", bin.Parent.Name, "net472", "FastRestore.Engine.exe");
        Assert.True(File.Exists(engine), $"Build the engine first: {engine}");

        string cache = Path.Combine(Path.GetTempPath(), "FastRestore.Tests", "drivers");
        FastTransferInstallation installation = FastTransferInstallation.Inspect(fastTransfer, null, File.Exists,
            exe => Version.TryParse(System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).FileVersion, out Version? v) ? v : null,
            (exe, file) => SingleFileBundle.Extract(exe, file, cache));
        Assert.True(installation.IsUsable, installation.Problem);
        Assert.True(installation.AppliesLog, $"FastTransfer {installation.Version} does not apply log backups.");
        _output.WriteLine($"FastTransfer {installation.Version}, driver {installation.DriverPath}");

        return point =>
        {
            var start = new System.Diagnostics.ProcessStartInfo(engine) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (string argument in new[] { "tables", "--driver", installation.DriverPath!, "--license", installation.LicensePath!, "--paths", string.Join(";", point.Files), "--restore-log", "true", "--index-dir", Path.Combine(cache, "index") })
                start.ArgumentList.Add(argument);
            using var process = System.Diagnostics.Process.Start(start)!;
            process.ErrorDataReceived += (_, _) => { };
            process.BeginErrorReadLine();
            string json = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return TablesResult.FromJson(json);
        };
    }

    private static List<T> Query<T>(SqlConnection connection, string sql, string database, Func<System.Data.IDataRecord, T> map)
    {
        using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@database", database);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(map(reader));
        return rows;
    }

    private static BackupFileState State(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? new BackupFileState(true, file.LastWriteTime, file.Length) : BackupFileState.Missing;
    }
}
