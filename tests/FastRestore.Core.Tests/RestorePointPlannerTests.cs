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

        public IReadOnlyList<RestorePoint> Plan(Guid? current = null, bool tde = false, bool withLogs = false) =>
            RestorePointPlanner.Plan(Sets, Families, p => Disk.TryGetValue(p, out var s) ? s : BackupFileState.Missing, "Sales", current ?? Db, tde, withLogs);

        /// <summary>A backup on disk whose log ends at <paramref name="last"/>; a log backup holds the log from <paramref name="first"/>.</summary>
        public BackupSetRecord Lsn(BackupSetRecord set, decimal? first, decimal last)
        {
            set.FirstLsn = first;
            set.LastLsn = last;
            foreach (MediaFamilyRecord family in Families.Where(f => f.MediaSetId == set.MediaSetId)) Disk[family.PhysicalDeviceName] = new BackupFileState(true, set.FinishDate, 1000);
            return set;
        }
    }

    /// <summary>Full at 100, differential at 300, log backups 90-150-200-250-320-400 in another directory.</summary>
    private static (History H, BackupSetRecord Full, BackupSetRecord Diff, BackupSetRecord[] Logs) LogHistory()
    {
        var h = new History();
        var full = h.Lsn(h.Add('D', "2026-11-15 01:00", @"D:\bak\full.bak"), 95, 100);
        var logs = new List<BackupSetRecord>();
        decimal[] ends = { 150, 200, 250, 320, 400 };
        decimal start = 90;
        for (int i = 0; i < ends.Length; i++)
        {
            if (i == 3) h.Lsn(h.Diff("2026-11-15 04:30", full, @"D:\bak\diff.bak"), 290, 300);
            logs.Add(h.Lsn(h.Add('L', $"2026-11-15 0{i + 2}:00", $@"D:\log\l{i + 1}.trn"), start, ends[i]));
            start = ends[i];
        }

        return (h, full, h.Sets.Single(s => s.IsDifferential), logs.ToArray());
    }

    [Fact]
    public void Log_backups_are_points_only_when_asked()
    {
        var (h, _, _, _) = LogHistory();
        Assert.Equal(2, h.Plan().Count);
        Assert.Equal(7, h.Plan(withLogs: true).Count);
    }

    [Fact]
    public void A_log_point_is_the_newest_base_and_the_log_backups_that_follow_it()
    {
        var (h, full, diff, logs) = LogHistory();
        var points = h.Plan(withLogs: true);
        Assert.All(points, p => Assert.True(p.IsRestorable, p.Set + ": " + p.Describe()));

        // Before the differential: the full and every log backup since it.
        RestorePoint third = PointOf(points, logs[2]);
        Assert.Equal(RestorePointKind.Log, third.Kind);
        Assert.Same(full, third.Base!.Set);
        Assert.Equal(new[] { logs[0], logs[1], logs[2] }, third.LogSets);
        Assert.Equal(new[] { @"D:\bak\full.bak", @"D:\log\l1.trn", @"D:\log\l2.trn", @"D:\log\l3.trn" }, third.Files);
        Assert.Equal(new[] { @"D:\log\l1.trn", @"D:\log\l2.trn", @"D:\log\l3.trn" }, third.LogFiles);
        Assert.Null(third.Directory);
        Assert.Contains("full backup of 2026-11-15 01:00:00 + 3 log backup(s)", third.Describe());

        // After it: the differential (with its full) and the log backup that holds its end, then the next one.
        RestorePoint fourth = PointOf(points, logs[3]);
        Assert.Same(diff, fourth.Base!.Set);
        Assert.Equal(new[] { logs[3] }, fourth.LogSets);
        Assert.Equal(new[] { @"D:\bak\full.bak", @"D:\bak\diff.bak", @"D:\log\l4.trn" }, fourth.Files);
        RestorePoint fifth = PointOf(points, logs[4]);
        Assert.Equal(new[] { logs[3], logs[4] }, fifth.LogSets);
        Assert.Equal(1000, fifth.FileSizes[@"D:\log\l5.trn"]);

        // In time order, the differential between the log backups.
        Assert.Equal(new[] { full, logs[0], logs[1], logs[2], diff, logs[3], logs[4] }.Select(s => s.FinishDate), points.Select(p => p.FinishDate));
    }

    [Fact]
    public void A_missing_log_backup_breaks_the_chain_until_the_next_base()
    {
        var (h, _, diff, logs) = LogHistory();
        h.Disk.Remove(@"D:\log\l2.trn");
        var points = h.Plan(withLogs: true);

        Assert.True(PointOf(points, logs[0]).IsRestorable);
        Assert.Equal(NotRestorableReason.FileMissing, PointOf(points, logs[1]).Reason);
        RestorePoint third = PointOf(points, logs[2]);
        Assert.Equal(NotRestorableReason.LogBackupNotRestorable, third.Reason);
        Assert.Contains("l2.trn", third.Describe());
        // the differential does not need them
        Assert.True(PointOf(points, logs[3]).IsRestorable);
        Assert.Same(diff, PointOf(points, logs[3]).Base!.Set);
    }

    [Fact]
    public void A_log_backup_no_chain_leads_to_is_shown_and_not_restorable()
    {
        var (h, full, _, logs) = LogHistory();
        // a hole in the LSNs: the third log backup starts after the end of the second
        logs[2].FirstLsn = 210;
        var before = h.Lsn(h.Add('L', "2026-11-14 23:00", @"D:\log\l0.trn"), 50, 90);
        var noLsn = h.Add('L', "2026-11-15 09:00", @"D:\log\l9.trn");
        h.OnDisk(@"D:\log\l9.trn", "2026-11-15 09:00");
        var points = h.Plan(withLogs: true);

        Assert.True(PointOf(points, logs[1]).IsRestorable);
        Assert.Equal(NotRestorableReason.LogChainBroken, PointOf(points, logs[2]).Reason);
        Assert.Equal(NotRestorableReason.LogChainBroken, PointOf(points, before).Reason);
        Assert.Equal(NotRestorableReason.LogChainBroken, PointOf(points, noLsn).Reason);
        Assert.True(PointOf(points, full).IsRestorable);
    }

    /// <summary>
    /// BACKUP LOG to the file of the full backup (NOINIT is the default): the driver applies every log backup its files
    /// hold, so only the last one of the file is a point; those in files of their own follow.
    /// </summary>
    [Fact]
    public void A_log_backup_followed_by_another_in_the_same_file_cannot_be_chosen()
    {
        var h = new History();
        var full = h.Lsn(h.Add('D', "2026-11-15 01:00", 1, Db, "Sales", null, @"D:\bak\full.bak"), 95, 100);
        var second = h.Lsn(h.Add('L', "2026-11-15 02:00", 2, Db, "Sales", null, @"D:\bak\full.bak"), 90, 150);
        var third = h.Lsn(h.Add('L', "2026-11-15 03:00", 3, Db, "Sales", null, @"D:\bak\full.bak"), 150, 200);
        var own = h.Lsn(h.Add('L', "2026-11-15 04:00", @"D:\log\l3.trn"), 200, 250);
        h.OnDisk(@"D:\bak\full.bak", "2026-11-15 03:00");
        var points = h.Plan(withLogs: true);

        // The full backup itself is read without its log, as before.
        Assert.True(PointOf(points, full).IsRestorable, PointOf(points, full).Describe());

        RestorePoint first = PointOf(points, second);
        Assert.Equal(NotRestorableReason.LaterLogBackupInSameFile, first.Reason);
        Assert.Contains("2026-11-15 03:00:00", first.Describe());

        RestorePoint last = PointOf(points, third);
        Assert.True(last.IsRestorable, last.Describe());
        Assert.Equal(new[] { @"D:\bak\full.bak" }, last.Files);
        Assert.Equal(2, last.LogCount);

        RestorePoint after = PointOf(points, own);
        Assert.True(after.IsRestorable, after.Describe());
        Assert.Equal(new[] { @"D:\bak\full.bak", @"D:\log\l3.trn" }, after.Files);

        // The same file written again: what it held before does not count.
        var again = h.Lsn(h.Add('D', "2026-11-16 01:00", 1, Db, "Sales", null, @"D:\bak\full.bak"), 295, 300);
        var newLog = h.Lsn(h.Add('L', "2026-11-16 02:00", 2, Db, "Sales", null, @"D:\bak\full.bak"), 290, 350);
        h.OnDisk(@"D:\bak\full.bak", "2026-11-16 02:00");
        points = h.Plan(withLogs: true);
        Assert.True(PointOf(points, again).IsRestorable);
        Assert.True(PointOf(points, newLog).IsRestorable, PointOf(points, newLog).Describe());
        Assert.Equal(NotRestorableReason.FileOverwritten, PointOf(points, third).Reason);
    }

    [Fact]
    public void A_base_that_cannot_be_read_gives_its_log_backups_to_the_one_before()
    {
        var (h, full, diff, logs) = LogHistory();
        h.Disk.Remove(@"D:\bak\diff.bak");
        var points = h.Plan(withLogs: true);

        Assert.False(PointOf(points, diff).IsRestorable);
        RestorePoint fifth = PointOf(points, logs[4]);
        Assert.True(fifth.IsRestorable, fifth.Describe());
        Assert.Same(full, fifth.Base!.Set);
        Assert.Equal(5, fifth.LogCount);
    }

    [Fact]
    public void Log_backups_of_another_database_in_the_file_or_too_many_of_them_are_refused()
    {
        var (h, _, _, logs) = LogHistory();
        h.Add('L', "2026-11-15 03:00", 2, OtherDb, "Hr", null, @"D:\log\l2.trn");
        var points = h.Plan(withLogs: true);
        Assert.Equal(NotRestorableReason.OtherDatabaseInSameFile, PointOf(points, logs[1]).Reason);
        Assert.Equal(NotRestorableReason.OtherDatabaseInSameFile, PointOf(points, logs[2]).Reason);

        // More paths than a command line holds.
        var big = new History();
        big.Lsn(big.Add('D', "2026-11-15 01:00", @"D:\bak\full.bak"), 95, 100);
        var many = new List<BackupSetRecord>();
        string folder = @"D:\log\" + new string('x', 180) + @"\";
        for (int i = 0; i < 200; i++) many.Add(big.Lsn(big.Add('L', "2026-11-15 02:00", $"{folder}l{i:000}.trn"), 100 + i, 101 + i));
        many[0].FirstLsn = 90;
        var bigPoints = big.Plan(withLogs: true);
        Assert.True(PointOf(bigPoints, many[50]).IsRestorable);
        Assert.Equal(NotRestorableReason.TooManyLogBackups, PointOf(bigPoints, many[199]).Reason);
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
