using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FastRestore.Core.Backups;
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
