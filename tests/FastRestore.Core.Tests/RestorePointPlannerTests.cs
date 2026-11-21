using System;
using System.Collections.Generic;
using System.Linq;
using FastRestore.Core.Backups;
using Xunit;

namespace FastRestore.Core.Tests;

public class RestorePointPlannerTests
{
    private static readonly Guid Db = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherDb = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>A small msdb: sets, their files, and the files on disk.</summary>
    private sealed class History
    {
        private int _mediaSet;
        private int _setId;
        public List<BackupSetRecord> Sets { get; } = new();
        public List<MediaFamilyRecord> Families { get; } = new();
        public Dictionary<string, BackupFileState> Disk { get; } = new(StringComparer.OrdinalIgnoreCase);

        public BackupSetRecord Add(char type, string finish, params string[] files) => Add(type, finish, 1, Db, "Sales", null, files);

        public BackupSetRecord Add(char type, string finish, int position, Guid databaseGuid, string database, BackupSetRecord? baseFull, params string[] files)
        {
            var set = new BackupSetRecord
            {
                DatabaseName = database,
                SetId = ++_setId,
                BackupSetUuid = Guid.NewGuid(),
                DatabaseGuid = databaseGuid,
                Type = type,
                FinishDate = DateTime.Parse(finish),
                Position = position,
                MediaSetId = ++_mediaSet,
                DifferentialBaseGuid = baseFull?.BackupSetUuid,
            };
            Sets.Add(set);
            for (int i = 0; i < files.Length; i++)
                Families.Add(new MediaFamilyRecord { MediaSetId = set.MediaSetId, FamilySequenceNumber = i + 1, DeviceType = 2, PhysicalDeviceName = files[i] });
            return set;
        }

        public BackupSetRecord Diff(string finish, BackupSetRecord baseFull, params string[] files) => Add('I', finish, 1, Db, "Sales", baseFull, files);

        public void OnDisk(string path, string lastWrite) => Disk[path] = new BackupFileState(true, DateTime.Parse(lastWrite));

        public IReadOnlyList<RestorePoint> Plan(Guid? current = null, bool tde = false) =>
            RestorePointPlanner.Plan(Sets, Families, p => Disk.TryGetValue(p, out var s) ? s : BackupFileState.Missing, "Sales", current ?? Db, tde);
    }

    [Fact]
    public void Backups_rewritten_in_the_same_second_keep_only_the_last_one()
    {
        var h = new History();
        var first = h.Add('D', "2026-10-29 01:58:57", @"D:\bak\x.bak");
        var second = h.Add('D', "2026-10-29 01:58:57", @"D:\bak\x.bak");
        h.OnDisk(@"D:\bak\x.bak", "2026-10-29 01:58:57");

        var points = h.Plan();
        Assert.Equal(NotRestorableReason.FileOverwritten, PointOf(points, first).Reason);
        Assert.True(PointOf(points, second).IsRestorable);
    }

    [Fact]
    public void Tde_database_needs_its_certificate()
    {
        var h = new History();
        var full = h.Add('D', "2026-11-15 01:00", @"D:\bak\full.bak");
        h.OnDisk(@"D:\bak\full.bak", "2026-11-15 01:00");

        RestorePoint point = PointOf(h.Plan(tde: true), full);
        Assert.Equal(NotRestorableReason.Encrypted, point.Reason);
        Assert.Contains("TDE", point.Describe());
    }

    private static RestorePoint PointOf(IReadOnlyList<RestorePoint> points, BackupSetRecord set) => points.Single(p => p.Set == set);

    [Fact]
    public void Full_with_its_file_is_restorable()
    {
        var h = new History();
        var full = h.Add('D', "2026-11-15 01:00", @"D:\bak\full.bak");
        h.OnDisk(@"D:\bak\full.bak", "2026-11-15 01:00");

        RestorePoint point = PointOf(h.Plan(), full);
        Assert.True(point.IsRestorable, point.Describe());
        Assert.Equal(RestorePointKind.Full, point.Kind);
        Assert.Equal(@"D:\bak", point.Directory);
        Assert.Equal(new[] { @"D:\bak\full.bak" }, point.Files);
    }

    [Fact]
    public void Differential_reads_its_full_first_then_itself()
    {
        var h = new History();
        var full = h.Add('D', "2026-11-15 01:00", @"D:\bak\full.bak");
        var diff = h.Diff("2026-11-16 01:00", full, @"D:\bak\diff1.bak");
        h.OnDisk(@"D:\bak\full.bak", "2026-11-15 01:00");
        h.OnDisk(@"D:\bak\diff1.bak", "2026-11-16 01:00");

        RestorePoint point = PointOf(h.Plan(), diff);
        Assert.True(point.IsRestorable, point.Describe());
        Assert.Equal(RestorePointKind.Differential, point.Kind);
        Assert.Equal(new[] { @"D:\bak\full.bak", @"D:\bak\diff1.bak" }, point.Files);
    }

    [Fact]
    public void Missing_file()
    {
        var h = new History();
        var full = h.Add('D', "2026-11-15 01:00", @"D:\bak\full.bak");

        RestorePoint point = PointOf(h.Plan(), full);
        Assert.Equal(NotRestorableReason.FileMissing, point.Reason);
    }

    [Fact]
    public void Differential_without_its_full_file_is_not_restorable()
    {
        var h = new History();
        var full = h.Add('D', "2026-11-15 01:00", @"D:\bak\full.bak");
        var diff = h.Diff("2026-11-16 01:00", full, @"D:\bak\diff1.bak");
        h.OnDisk(@"D:\bak\diff1.bak", "2026-11-16 01:00");

        Assert.Equal(NotRestorableReason.BaseFullNotRestorable, PointOf(h.Plan(), diff).Reason);
    }

    [Fact]
    public void Differential_whose_full_is_unknown_or_copy_only()
    {
        var h = new History();
        var copyOnly = h.Add('D', "2026-11-15 01:00", @"D:\bak\copy.bak");
        copyOnly.IsCopyOnly = true;
        var diff = h.Diff("2026-11-16 01:00", copyOnly, @"D:\bak\diff1.bak");
        var orphan = h.Add('I', "2026-11-17 01:00", @"D:\bak\diff2.bak");
        h.OnDisk(@"D:\bak\copy.bak", "2026-11-15 01:00");
        h.OnDisk(@"D:\bak\diff1.bak", "2026-11-16 01:00");
        h.OnDisk(@"D:\bak\diff2.bak", "2026-11-17 01:00");

        var points = h.Plan();
        Assert.Equal(NotRestorableReason.BaseFullMissing, PointOf(points, diff).Reason);
        Assert.Equal(NotRestorableReason.BaseFullMissing, PointOf(points, orphan).Reason);
        Assert.True(PointOf(points, copyOnly).IsRestorable, "a copy-only full is restorable alone");
    }

    [Fact]
    public void File_rewritten_WITH_INIT_keeps_only_the_last_backup()
    {
        var h = new History();
        var monday = h.Add('D', "2026-11-16 01:00", @"D:\bak\Sales.bak");
        var tuesday = h.Add('D', "2026-11-17 01:00", @"D:\bak\Sales.bak");
        h.OnDisk(@"D:\bak\Sales.bak", "2026-11-17 01:00");

        var points = h.Plan();
        Assert.Equal(NotRestorableReason.FileOverwritten, PointOf(points, monday).Reason);
        Assert.True(PointOf(points, tuesday).IsRestorable);
    }

    [Fact]
    public void File_appended_WITH_NOINIT_with_a_newer_differential()
    {
        var h = new History();
        var full = h.Add('D', "2026-11-15 01:00", 1, Db, "Sales", null, @"D:\bak\Sales.bak");
        var diff1 = h.Add('I', "2026-11-16 01:00", 2, Db, "Sales", full, @"D:\bak\Sales.bak");
        var diff2 = h.Add('I', "2026-11-17 01:00", 3, Db, "Sales", full, @"D:\bak\Sales.bak");
        h.OnDisk(@"D:\bak\Sales.bak", "2026-11-17 01:00");

        var points = h.Plan();
        Assert.True(PointOf(points, diff2).IsRestorable, PointOf(points, diff2).Describe());
        Assert.Equal(new[] { @"D:\bak\Sales.bak" }, PointOf(points, diff2).Files);
        // FastTransfer would read the newest differential of the file, whatever is asked.
        Assert.Equal(NotRestorableReason.NewerBackupInSameFile, PointOf(points, diff1).Reason);
        Assert.Equal(NotRestorableReason.NewerBackupInSameFile, PointOf(points, full).Reason);
    }

    [Fact]
    public void A_later_log_backup_in_the_same_file_does_not_matter()
    {
        var h = new History();
        var full = h.Add('D', "2026-11-15 01:00", 1, Db, "Sales", null, @"D:\bak\Sales.bak");
        h.Add('L', "2026-11-15 02:00", 2, Db, "Sales", null, @"D:\bak\Sales.bak");
        h.OnDisk(@"D:\bak\Sales.bak", "2026-11-15 02:00");

        Assert.True(PointOf(h.Plan(), full).IsRestorable);
    }

    [Fact]
    public void Another_database_in_the_same_file_is_refused()
    {
        var h = new History();
        var full = h.Add('D', "2026-11-15 01:00", 1, Db, "Sales", null, @"D:\bak\all.bak");
        h.Add('D', "2026-11-15 01:05", 2, OtherDb, "Hr", null, @"D:\bak\all.bak");
        h.OnDisk(@"D:\bak\all.bak", "2026-11-15 01:05");

        RestorePoint point = PointOf(h.Plan(), full);
        Assert.Equal(NotRestorableReason.OtherDatabaseInSameFile, point.Reason);
        Assert.Contains("Hr", point.Detail);
    }

    [Fact]
    public void Another_database_that_overwrote_the_file()
    {
        var h = new History();
        var full = h.Add('D', "2026-11-15 01:00", 1, Db, "Sales", null, @"D:\bak\x.bak");
        h.Add('D', "2026-11-16 01:00", 1, OtherDb, "Hr", null, @"D:\bak\x.bak");
        h.OnDisk(@"D:\bak\x.bak", "2026-11-16 01:00");

        Assert.Equal(NotRestorableReason.FileOverwritten, PointOf(h.Plan(), full).Reason);
    }

    [Fact]
    public void File_older_than_the_backup_is_not_that_backup()
    {
        var h = new History();
        var full = h.Add('D', "2026-11-15 01:00", @"D:\bak\full.bak");
        h.OnDisk(@"D:\bak\full.bak", "2026-11-10 01:00");

        Assert.Equal(NotRestorableReason.FileOlderThanBackup, PointOf(h.Plan(), full).Reason);
    }

    [Fact]
    public void Striped_backup_needs_every_stripe()
    {
        var h = new History();
        var full = h.Add('D', "2026-11-15 01:00", @"D:\bak\s1.bak", @"D:\bak\s2.bak");
        h.OnDisk(@"D:\bak\s1.bak", "2026-11-15 01:00");

        Assert.Equal(NotRestorableReason.FileMissing, PointOf(h.Plan(), full).Reason);

        h.OnDisk(@"D:\bak\s2.bak", "2026-11-15 01:00");
        RestorePoint point = PointOf(h.Plan(), full);
        Assert.True(point.IsRestorable);
        Assert.Equal(2, point.Files.Count);
    }

    [Fact]
    public void Mirrored_backup_uses_a_complete_mirror()
    {
        var h = new History();
        var full = h.Add('D', "2026-11-15 01:00", @"D:\bak\m0.bak");
        h.Families.Add(new MediaFamilyRecord { MediaSetId = full.MediaSetId, FamilySequenceNumber = 1, Mirror = 1, DeviceType = 2, PhysicalDeviceName = @"E:\mirror\m1.bak" });
        h.OnDisk(@"E:\mirror\m1.bak", "2026-11-15 01:00");

        RestorePoint point = PointOf(h.Plan(), full);
        Assert.True(point.IsRestorable, point.Describe());
        Assert.Equal(new[] { @"E:\mirror\m1.bak" }, point.Files);
    }

    [Fact]
    public void Full_and_differential_in_different_directories()
    {
        var h = new History();
        var full = h.Add('D', "2026-11-15 01:00", @"D:\bak\FULL\full.bak");
        var diff = h.Diff("2026-11-16 01:00", full, @"D:\bak\DIFF\diff.bak");
        h.OnDisk(@"D:\bak\FULL\full.bak", "2026-11-15 01:00");
        h.OnDisk(@"D:\bak\DIFF\diff.bak", "2026-11-16 01:00");

        Assert.Equal(NotRestorableReason.FilesInSeveralDirectories, PointOf(h.Plan(), diff).Reason);
    }

    [Fact]
    public void Other_lineage_url_damaged_and_encrypted()
    {
        var h = new History();
        var old = h.Add('D', "2026-11-10 01:00", 1, OtherDb, "Sales", null, @"D:\bak\old.bak");
        var url = h.Add('D', "2026-11-11 01:00", @"https://acct.blob.core.windows.net/c/x.bak");
        h.Families.Single(f => f.MediaSetId == url.MediaSetId).DeviceType = 9;
        var damaged = h.Add('D', "2026-11-12 01:00", @"D:\bak\damaged.bak");
        damaged.IsDamaged = true;
        var encrypted = h.Add('D', "2026-11-13 01:00", @"D:\bak\enc.bak");
        encrypted.IsEncrypted = true;
        foreach (string f in new[] { "old", "damaged", "enc" }) h.OnDisk($@"D:\bak\{f}.bak", "2026-11-14 01:00");

        var points = h.Plan();
        Assert.Equal(NotRestorableReason.OtherDatabaseLineage, PointOf(points, old).Reason);
        Assert.Equal(NotRestorableReason.NotOnDisk, PointOf(points, url).Reason);
        Assert.Equal(NotRestorableReason.Damaged, PointOf(points, damaged).Reason);
        Assert.Equal(NotRestorableReason.Encrypted, PointOf(points, encrypted).Reason);
    }

    [Fact]
    public void Only_the_database_own_full_and_differential_become_points()
    {
        var h = new History();
        h.Add('D', "2026-11-15 01:00", 1, Db, "Sales", null, @"D:\bak\a.bak");
        h.Add('L', "2026-11-15 02:00", 2, Db, "Sales", null, @"D:\bak\a.bak");
        h.Add('D', "2026-11-15 03:00", 3, OtherDb, "Hr", null, @"D:\bak\a.bak");

        Assert.Single(h.Plan());
    }

    [Fact]
    public void Calendar_marks_the_latest_restorable_point_of_each_day()
    {
        var h = new History();
        var full = h.Add('D', "2026-11-15 01:00", @"D:\bak\full.bak");
        var diff = h.Diff("2026-11-15 13:00", full, @"D:\bak\diff1.bak");
        var lost = h.Diff("2026-11-16 13:00", full, @"D:\bak\lost.bak");
        h.OnDisk(@"D:\bak\full.bak", "2026-11-15 01:00");
        h.OnDisk(@"D:\bak\diff1.bak", "2026-11-15 13:00");

        var points = h.Plan();
        var days = RestoreCalendar.ByDay(points);
        RestoreDay fifteenth = days[new DateTime(2026, 11, 15)];
        Assert.Equal(DayMark.Differential, fifteenth.Mark);
        Assert.Same(PointOf(points, diff), fifteenth.Latest);
        Assert.Equal(2, fifteenth.Points.Count);
        Assert.Equal(DayMark.None, days[new DateTime(2026, 11, 16)].Mark);
        Assert.Same(PointOf(points, diff), RestoreCalendar.MostRecent(points));
        Assert.False(PointOf(points, lost).IsRestorable);
    }
}
