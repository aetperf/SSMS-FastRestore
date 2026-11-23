using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FastRestore.Core.Backups;

/// <summary>
/// Turns the msdb history of a database into restore points, and decides which ones FastTransfer can read with the
/// files still present. FastTransfer (<c>backup_mssql</c>) reads the latest version the files it is given hold,
/// from one directory, and refuses files holding several databases. A point is restorable only when its files are
/// present, still hold that backup, sit in one directory, and hold nothing newer of the database nor anything of
/// another database.
/// </summary>
public static class RestorePointPlanner
{
    private const int DiskDevice = 2;

    /// <summary>A file written up to this long before the backup's finish date is still taken for it.</summary>
    private static readonly TimeSpan WriteTolerance = TimeSpan.FromMinutes(2);

    /// <param name="sets">Every set of the history query: the database's own and the others written to its files.</param>
    /// <param name="databaseName">The database whose points are wanted.</param>
    /// <param name="currentDatabaseGuid">The live database's GUID: points of other lineages are not restorable.</param>
    public static IReadOnlyList<RestorePoint> Plan(
        IReadOnlyList<BackupSetRecord> sets,
        IReadOnlyList<MediaFamilyRecord> families,
        Func<string, BackupFileState> fileState,
        string databaseName,
        Guid? currentDatabaseGuid,
        bool databaseUsesTde = false)
    {
        var planner = new Context(sets, families, fileState, currentDatabaseGuid, databaseUsesTde);
        var points = new List<RestorePoint>();
        foreach (BackupSetRecord set in sets
                     .Where(s => (s.IsFull || s.IsDifferential) && string.Equals(s.DatabaseName, databaseName, StringComparison.OrdinalIgnoreCase))
                     .OrderBy(s => s.FinishDate).ThenBy(s => s.SetId))
        {
            points.Add(planner.Point(set));
        }

        return points;
    }

    private sealed class Context
    {
        private readonly Dictionary<int, List<MediaFamilyRecord>> _families;
        private readonly Dictionary<Guid, BackupSetRecord> _byUuid = new();
        private readonly Dictionary<string, List<BackupSetRecord>> _setsByPath = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, BackupFileState> _states = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<BackupSetRecord, (List<string> Files, NotRestorableReason Reason, string? Detail)> _own = new();
        private readonly Func<string, BackupFileState> _fileState;
        private readonly Guid? _currentDatabaseGuid;
        private readonly bool _tde;

        public Context(IReadOnlyList<BackupSetRecord> sets, IReadOnlyList<MediaFamilyRecord> families, Func<string, BackupFileState> fileState, Guid? currentDatabaseGuid, bool tde)
        {
            _fileState = fileState;
            _currentDatabaseGuid = currentDatabaseGuid;
            _tde = tde;
            _families = families.GroupBy(f => f.MediaSetId).ToDictionary(g => g.Key, g => g.ToList());
            foreach (BackupSetRecord set in sets)
            {
                _byUuid[set.BackupSetUuid] = set;
                foreach (MediaFamilyRecord family in FamiliesOf(set))
                {
                    if (!_setsByPath.TryGetValue(family.PhysicalDeviceName, out var list)) _setsByPath[family.PhysicalDeviceName] = list = new List<BackupSetRecord>();
                    if (!list.Contains(set)) list.Add(set);
                }
            }
        }

        public RestorePoint Point(BackupSetRecord set)
        {
            BackupSetRecord? baseFull = null;
            if (set.IsDifferential && set.DifferentialBaseGuid is Guid baseGuid && _byUuid.TryGetValue(baseGuid, out var found)) baseFull = found;
            var point = new RestorePoint(set, baseFull);

            var (files, reason, detail) = OwnFiles(set);
            if (set.IsDifferential) point.DifferentialFiles = files;
            else point.FullFiles = files;
            if (reason != NotRestorableReason.None) return Result(point, files, reason, detail);

            var read = new List<BackupSetRecord> { set };
            if (set.IsDifferential)
            {
                if (baseFull is null || !baseFull.IsFull || baseFull.IsCopyOnly) return Result(point, files, NotRestorableReason.BaseFullMissing, null);

                var (baseFiles, baseReason, baseDetail) = OwnFiles(baseFull);
                if (baseReason != NotRestorableReason.None)
                {
                    var probe = new RestorePoint(baseFull, null) { Reason = baseReason, Detail = baseDetail };
                    return Result(point, files, NotRestorableReason.BaseFullNotRestorable, probe.Describe());
                }

                point.FullFiles = baseFiles;
                files = baseFiles.Concat(files.Where(f => !baseFiles.Contains(f, StringComparer.OrdinalIgnoreCase))).ToList();
                read.Add(baseFull);
            }

            // What else the files still hold decides what FastTransfer reads.
            var others = files.SelectMany(f => _setsByPath.TryGetValue(f, out var inFile) ? inFile : new List<BackupSetRecord>())
                .Distinct()
                .Where(s => !read.Contains(s) && !IsOverwrittenEverywhere(s, files))
                .OrderBy(s => s.FinishDate).ThenBy(s => s.SetId)
                .ToList();

            BackupSetRecord? otherDatabase = others.FirstOrDefault(s => s.DatabaseGuid != set.DatabaseGuid);
            if (otherDatabase is not null)
                return Result(point, files, NotRestorableReason.OtherDatabaseInSameFile, $"{otherDatabase.DatabaseName}, {otherDatabase.FinishDate:yyyy-MM-dd HH:mm}");

            BackupSetRecord? newer = others.FirstOrDefault(s => !s.IsLog && IsLater(s, set));
            if (newer is not null)
                return Result(point, files, NotRestorableReason.NewerBackupInSameFile, $"{Describe(newer)} of {newer.FinishDate:yyyy-MM-dd HH:mm}");

            string?[] directories = files.Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (directories.Length != 1) return Result(point, files, NotRestorableReason.FilesInSeveralDirectories, null);

            Result(point, files, NotRestorableReason.None, null);
            point.Directory = directories[0];
            return point;
        }

        private static string Describe(BackupSetRecord set) => set.Type switch
        {
            'D' => "full",
            'I' => "differential",
            _ => "file or partial backup",
        };

        private RestorePoint Result(RestorePoint point, List<string> files, NotRestorableReason reason, string? detail)
        {
            point.Files = files;
            var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in files.Concat(point.FullFiles).Concat(point.DifferentialFiles))
            {
                if (State(file).Length is long length) sizes[file] = length;
            }

            point.FileSizes = sizes;
            point.Reason = reason;
            point.Detail = detail;
            return point;
        }

        private IEnumerable<MediaFamilyRecord> FamiliesOf(BackupSetRecord set) =>
            _families.TryGetValue(set.MediaSetId, out var list) ? list : Enumerable.Empty<MediaFamilyRecord>();

        private BackupFileState State(string path)
        {
            if (!_states.TryGetValue(path, out var state)) _states[path] = state = _fileState(path) ?? BackupFileState.Missing;
            return state;
        }

        /// <summary>The files of one set and the reason it cannot be read, independently of any differential.</summary>
        private (List<string> Files, NotRestorableReason Reason, string? Detail) OwnFiles(BackupSetRecord set)
        {
            if (_own.TryGetValue(set, out var known)) return known;
            var result = ResolveFiles(set);
            _own[set] = result;
            return result;
        }

        private (List<string>, NotRestorableReason, string?) ResolveFiles(BackupSetRecord set)
        {
            var none = new List<string>();
            if (_currentDatabaseGuid is Guid current && set.DatabaseGuid != current) return (none, NotRestorableReason.OtherDatabaseLineage, null);
            if (set.IsDamaged) return (none, NotRestorableReason.Damaged, null);

            var families = FamiliesOf(set).ToList();
            if (families.Count == 0 || families.Any(f => f.DeviceType is int device && device != DiskDevice)) return (none, NotRestorableReason.NotOnDisk, null);

            // Any complete mirror will do; the first one found wins.
            (NotRestorableReason Reason, string? Detail)? firstProblem = null;
            foreach (var mirror in families.GroupBy(f => f.Mirror).OrderBy(g => g.Key))
            {
                var stripes = mirror.OrderBy(f => f.FamilySequenceNumber).Select(f => f.PhysicalDeviceName).ToList();
                var problem = CheckFiles(set, stripes);
                if (problem is null)
                {
                    if (set.IsEncrypted) return (stripes, NotRestorableReason.Encrypted, null);
                    if (_tde) return (stripes, NotRestorableReason.Encrypted, "TDE");
                    return (stripes, NotRestorableReason.None, null);
                }
                firstProblem ??= problem;
            }

            return (none, firstProblem!.Value.Reason, firstProblem.Value.Detail);
        }

        private (NotRestorableReason, string?)? CheckFiles(BackupSetRecord set, List<string> stripes)
        {
            foreach (string path in stripes)
            {
                BackupFileState file = State(path);
                if (!file.Exists) return (NotRestorableReason.FileMissing, path);
                if (IsOverwrittenIn(set, path)) return (NotRestorableReason.FileOverwritten, path);
                if (file.LastWriteTime is DateTime written && written < set.FinishDate - WriteTolerance) return (NotRestorableReason.FileOlderThanBackup, path);
            }

            return null;
        }

        /// <summary>A later backup written to the same file at the same position or before it rewrote this one.</summary>
        private bool IsOverwrittenIn(BackupSetRecord set, string path) =>
            _setsByPath.TryGetValue(path, out var inFile)
            && inFile.Any(other => other != set && IsLater(other, set) && other.Position <= set.Position);

        /// <summary>Written after: msdb's insertion order, or the finish date when the ids are unknown.</summary>
        private static bool IsLater(BackupSetRecord a, BackupSetRecord b) =>
            a.SetId != 0 && b.SetId != 0 ? a.SetId > b.SetId : a.FinishDate > b.FinishDate;

        /// <summary>No longer in any of <paramref name="files"/> it was written to.</summary>
        private bool IsOverwrittenEverywhere(BackupSetRecord set, List<string> files) =>
            FamiliesOf(set).Select(f => f.PhysicalDeviceName)
                .Where(p => files.Contains(p, StringComparer.OrdinalIgnoreCase))
                .All(p => IsOverwrittenIn(set, p));
    }
}
