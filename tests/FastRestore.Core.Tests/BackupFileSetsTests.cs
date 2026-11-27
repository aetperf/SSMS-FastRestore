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
