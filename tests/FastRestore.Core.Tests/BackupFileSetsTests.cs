using System;
using System.Linq;
using FastRestore.Core;
using FastRestore.Core.Backups;
using FastRestore.Core.Engine;
using Xunit;

namespace FastRestore.Core.Tests;

public class BackupFileSetsTests
{
    private const string FullGuid = "E3FE0803-7B9E-47A0-A22B-2FD196354AC9";
    private const string Family = "11111111-2222-3333-4444-555555555555";

    private static BackupSetRow[] Rows() => new[]
    {
        new BackupSetRow
        {
            MediaSet = 1, FamilyCount = 2, Files = @"C:\bak\db_1.bak;C:\bak\db_2.bak", Position = 1, Kind = "full", Usable = true, Complete = true,
            BackupSetGuid = FullGuid, FamilyGuid = Family, DatabaseName = "tpch", ServerName = "SRV", FinishDate = "2026-11-01 23:44:48",
        },
        new BackupSetRow
        {
            MediaSet = 2, FamilyCount = 1, Files = @"C:\bak\db_diff.bak", Position = 1, Kind = "differential", Usable = true, Complete = true,
            BackupSetGuid = "80A6879D-BD1A-49A0-B3E6-A81346EE5C4E", DifferentialBaseGuid = FullGuid, FamilyGuid = Family, DatabaseName = "tpch",
            FinishDate = "2026-11-22 01:04:29",
        },
        new BackupSetRow { MediaSet = 3, FamilyCount = 1, Files = @"C:\bak\notes.txt" },
        new BackupSetRow { MediaSet = 0, Problem = "db_s1.bak is stripe 1 of a backup striped over 3 files" },
    };

    [Fact]
    public void Rows_become_the_history_of_msdb()
    {
        BackupFileSets f = BackupFileSets.From(Rows());
        Assert.Equal(2, f.Sets.Count);
        BackupSetRecord full = f.Sets[0], diff = f.Sets[1];
        Assert.True(full.IsFull);
        Assert.False(full.IsCopyOnly);
        Assert.Equal(new DateTime(2026, 11, 1, 23, 44, 48), full.FinishDate);
        Assert.Equal(Guid.Parse(Family), full.DatabaseGuid);
        Assert.True(diff.IsDifferential);
        Assert.Equal(Guid.Parse(FullGuid), diff.DifferentialBaseGuid);
        Assert.Equal(new[] { @"C:\bak\db_1.bak", @"C:\bak\db_2.bak" }, f.Families.Where(m => m.MediaSetId == 1).OrderBy(m => m.FamilySequenceNumber).Select(m => m.PhysicalDeviceName));
        Assert.Equal(new[] { "tpch" }, f.Databases);
        Assert.Equal(2, f.Problems.Count);
        Assert.Contains(f.Problems, p => p.Contains("notes.txt") && p.Contains("no backup set"));
        Assert.Contains(f.Problems, p => p.Contains("striped over 3 files"));
    }

    [Fact]
    public void Log_backups_among_the_files_are_told_and_left_out()
    {
        Assert.Null(BackupFileSets.From(Rows()).LogBackupsNote);

        BackupSetRow Log(int media, string file) => new()
        {
            MediaSet = media, FamilyCount = 1, Files = file, Position = 1, Kind = "log", Usable = false, Complete = true,
            BackupSetGuid = Guid.NewGuid().ToString(), FamilyGuid = Family, DatabaseName = "tpch", FinishDate = "2026-11-22 02:00:00",
        };
        BackupFileSets one = BackupFileSets.From(Rows().Concat(new[] { Log(4, @"C:\bak\db_1.trn") }));
        Assert.StartsWith("1 log backup in these files is not used", one.LogBackupsNote);

        BackupFileSets f = BackupFileSets.From(Rows().Concat(new[] { Log(4, @"C:\bak\db_1.trn"), Log(5, @"C:\bak\db_2.trn") }));
        Assert.StartsWith("2 log backups in these files are not used", f.LogBackupsNote);
        Assert.Equal(2, f.Problems.Count);

        // The restore points are those of the full and the differential, with their files only.
        var points = RestorePointPlanner.Plan(f.Sets, f.Families, _ => new BackupFileState(true, new DateTime(2026, 11, 23), 1000), "tpch", null);
        Assert.Equal(2, points.Count);
        Assert.True(points.All(p => p.IsRestorable), string.Join("; ", points.Select(p => p.Describe())));
        Assert.DoesNotContain(points.SelectMany(p => p.Files), file => file.EndsWith(".trn"));

        // Log backups alone: no database to restore from.
        Assert.Empty(BackupFileSets.From(new[] { Log(1, @"C:\bak\db_1.trn") }).Databases);
    }

    [Theory]
    [InlineData("44:3617:1", "44000000361700001")]
    [InlineData("46:402:1", "46000000040200001")]
    [InlineData("1000:4294967295:65535", "1000429496729565535")]
    public void An_lsn_of_the_driver_is_the_number_of_msdb(string text, string expected) =>
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), BackupFileSets.Lsn(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0:0:0")]
    [InlineData("0000003C:00014BDB:0001x")]
    public void An_lsn_missing_or_unreadable_is_none(string? text) => Assert.Null(BackupFileSets.Lsn(text));

    [Fact]
    public void Log_backups_of_the_files_are_chained_by_their_lsns()
    {
        BackupSetRow[] rows =
        {
            new() { MediaSet = 1, FamilyCount = 1, Files = @"C:\bak\f.bak", Position = 1, Kind = "full", Usable = true, Complete = true, BackupSetGuid = FullGuid, FamilyGuid = Family, DatabaseName = "tpch", FinishDate = "2026-11-29 01:56:14", FirstLsn = "44:3617:1", LastLsn = "46:47:1" },
            new() { MediaSet = 2, FamilyCount = 1, Files = @"C:\bak\l1.trn", Position = 1, Kind = "log", Complete = true, BackupSetGuid = Guid.NewGuid().ToString(), FamilyGuid = Family, DatabaseName = "tpch", FinishDate = "2026-11-29 01:57:00", FirstLsn = "44:3617:1", LastLsn = "46:402:1" },
            new() { MediaSet = 3, FamilyCount = 1, Files = @"C:\bak\l2.trn", Position = 1, Kind = "log", Complete = true, BackupSetGuid = Guid.NewGuid().ToString(), FamilyGuid = Family, DatabaseName = "tpch", FinishDate = "2026-11-29 01:58:00", FirstLsn = "46:402:1", LastLsn = "46:1570:1" },
        };
        BackupFileSets f = BackupFileSets.From(rows);
        var points = RestorePointPlanner.Plan(f.Sets, f.Families, _ => new BackupFileState(true, new DateTime(2026, 11, 30), 1000), "tpch", null, withLogs: true);
        Assert.Equal(3, points.Count);
        Assert.True(points.All(p => p.IsRestorable), string.Join("; ", points.Select(p => p.Describe())));
        Assert.Equal(new[] { @"C:\bak\f.bak", @"C:\bak\l1.trn", @"C:\bak\l2.trn" }, points.Last().Files);
    }

    [Fact]
    public void The_planner_tells_the_restore_points_of_the_files()
    {
        BackupFileSets f = BackupFileSets.From(Rows());
        var points = RestorePointPlanner.Plan(f.Sets, f.Families, _ => new BackupFileState(true, new DateTime(2026, 11, 23), 1000), "tpch", null);
        Assert.Equal(2, points.Count);
        Assert.True(points.All(p => p.IsRestorable), string.Join("; ", points.Select(p => p.Describe())));
        RestorePoint latest = points.Last();
        Assert.Equal(RestorePointKind.Differential, latest.Kind);
        Assert.Equal(new[] { @"C:\bak\db_1.bak", @"C:\bak\db_2.bak", @"C:\bak\db_diff.bak" }, latest.Files);
        Assert.Equal(@"C:\bak", latest.Directory);
    }

    [Fact]
    public void The_size_and_the_compression_come_from_the_files()
    {
        BackupFileSets f = BackupFileSets.From(Rows(), path => new BackupFileState(true, null, path.EndsWith("diff.bak") ? 300 : 1000), path => path.EndsWith("diff.bak") ? false : true);
        Assert.Equal(2000, f.Sets[0].CompressedSize);
        Assert.True(f.Sets[0].IsCompressed);
        Assert.Equal(300, f.Sets[1].CompressedSize);
        Assert.False(f.Sets[1].IsCompressed);

        // two backups in one file: each shows the size of the file
        BackupSetRow[] rows = Rows();
        BackupSetRow second = new()
        {
            MediaSet = 2, FamilyCount = 1, Files = rows[1].Files, Position = 2, Kind = "differential", Usable = true, Complete = true,
            BackupSetGuid = "90A6879D-BD1A-49A0-B3E6-A81346EE5C4E", DifferentialBaseGuid = FullGuid, FamilyGuid = Family, DatabaseName = "tpch",
            FinishDate = "2026-11-23 01:04:29",
        };
        f = BackupFileSets.From(rows.Append(second), _ => new BackupFileState(true, null, 300));
        Assert.All(f.Sets.Where(s => s.IsDifferential), s => Assert.Equal(300, s.CompressedSize));
        Assert.Null(f.Sets[0].Compressed);

        // a file this machine does not see: no size
        f = BackupFileSets.From(Rows(), path => path.EndsWith("diff.bak") ? BackupFileState.Missing : new BackupFileState(true, null, 1000));
        Assert.Null(f.Sets[1].CompressedSize);
    }

    [Fact]
    public void A_compressed_backup_starts_with_MSSQLBAK()
    {
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fr-head-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(dir);
        try
        {
            string Write(string name, string head)
            {
                string path = System.IO.Path.Combine(dir, name);
                System.IO.File.WriteAllBytes(path, System.Text.Encoding.ASCII.GetBytes(head + "\0\0\0\0rest"));
                return path;
            }

            Assert.True(BackupFileSets.IsCompressedFile(Write("c.bak", "MSSQLBAK")));
            Assert.False(BackupFileSets.IsCompressedFile(Write("u.bak", "TAPE")));
            Assert.Null(BackupFileSets.IsCompressedFile(Write("t.txt", "hello wo")));
            Assert.Null(BackupFileSets.IsCompressedFile(System.IO.Path.Combine(dir, "missing.bak")));
        }
        finally
        {
            System.IO.Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData("copy-only full", 'D')]
    [InlineData("multi-base differential", 'I')]
    [InlineData("log", 'L')]
    [InlineData("file, filegroup or partial", 'F')]
    [InlineData("unknown", '?')]
    public void Kinds(string kind, char type) => Assert.Equal(type, BackupFileSets.TypeOf(kind));

    [Theory]
    [InlineData("Server[@Name='MSI\\SS2025']/DatabasesFolder")]
    [InlineData("Server[@Name='MSI\\SS2025']/Folder[@Name='Databases' and @Type='Databases']")]
    public void The_Databases_folder(string urn)
    {
        ObjectExplorerNode node = ObjectExplorerNode.FromNavigationContext(urn);
        Assert.Equal(NodeKind.Databases, node.Kind);
        Assert.Equal(@"MSI\SS2025", node.Server);
        Assert.Null(node.Database);
        Assert.Equal("tpch", node.WithDatabase("tpch").Database);
        Assert.Equal(NodeKind.Databases, node.WithDatabase("tpch").Kind);
    }
}
