using System;
using System.Collections.Generic;

namespace FastRestore.Core.Backups;

public enum RestorePointKind
{
    Full,
    Differential,

    /// <summary>The end of a log backup: a full or differential backup, and the log backups that follow it applied.</summary>
    Log,
}

/// <summary>Why a point cannot be restored. <see cref="None"/>: it can.</summary>
public enum NotRestorableReason
{
    None,
    OtherDatabaseLineage,
    NotOnDisk,
    FileMissing,
    FileOverwritten,
    FileOlderThanBackup,
    Damaged,
    Encrypted,
    BaseFullMissing,
    BaseFullNotRestorable,
    NewerBackupInSameFile,
    OtherDatabaseInSameFile,
    FilesInSeveralDirectories,
    LogChainBroken,
    LogBackupNotRestorable,
    TooManyLogBackups,
    LaterLogBackupInSameFile,
}

/// <summary>
/// A version of the database that FastTransfer can read: a full backup, a differential with its full, or (log backups
/// applied) one of those followed by a chain of log backups, up to the end of the last one.
/// </summary>
public sealed class RestorePoint
{
    internal RestorePoint(BackupSetRecord set, BackupSetRecord? baseFull)
    {
        Set = set;
        BaseFull = baseFull;
    }

    public BackupSetRecord Set { get; }

    /// <summary>For a differential, its base full backup (when msdb knows it).</summary>
    public BackupSetRecord? BaseFull { get; }

    public RestorePointKind Kind => Set.IsLog ? RestorePointKind.Log : Set.IsDifferential ? RestorePointKind.Differential : RestorePointKind.Full;

    /// <summary>For a log point: the full or differential point its log backups are applied to. Null when no chain leads to it.</summary>
    public RestorePoint? Base { get; internal set; }

    /// <summary>For a log point: the log backups applied after <see cref="Base"/>, in order; the last one is <see cref="Set"/>.</summary>
    public IReadOnlyList<BackupSetRecord> LogSets => _logChain is null ? Array.Empty<BackupSetRecord>() : new ChainSlice(_logChain, _logCount);

    public int LogCount => _logCount;

    /// <summary>For a log point: the files of its log backups, in the order they are applied.</summary>
    public IReadOnlyList<string> LogFiles => _logDetails?.Value.LogFiles ?? Array.Empty<string>();

    /// <summary>The chain is shared by the points of a base (thousands of log backups): each point takes its first <see cref="_logCount"/>.</summary>
    private List<BackupSetRecord>? _logChain;
    private int _logCount;
    private Lazy<LogDetails>? _logDetails;

    internal void SetLogChain(RestorePoint? basePoint, List<BackupSetRecord> chain, int count, Func<RestorePoint, LogDetails> details)
    {
        Base = basePoint;
        _logChain = chain;
        _logCount = count;
        _logDetails = new Lazy<LogDetails>(() => details(this));
        if (basePoint is not null)
        {
            FullFiles = basePoint.FullFiles;
            DifferentialFiles = basePoint.DifferentialFiles;
        }
    }

    internal sealed class LogDetails
    {
        public IReadOnlyList<string> Files { get; set; } = Array.Empty<string>();
        public IReadOnlyList<string> LogFiles { get; set; } = Array.Empty<string>();
        public IReadOnlyDictionary<string, long> FileSizes { get; set; } = new Dictionary<string, long>();
    }

    private sealed class ChainSlice : IReadOnlyList<BackupSetRecord>
    {
        private readonly List<BackupSetRecord> _chain;

        public ChainSlice(List<BackupSetRecord> chain, int count)
        {
            _chain = chain;
            Count = count;
        }

        public int Count { get; }

        public BackupSetRecord this[int index] => index < Count ? _chain[index] : throw new ArgumentOutOfRangeException(nameof(index));

        public IEnumerator<BackupSetRecord> GetEnumerator()
        {
            for (int i = 0; i < Count; i++) yield return _chain[i];
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public DateTime FinishDate => Set.FinishDate;

    /// <summary>Every file FastTransfer reads, full first: all stripes of the full, then of the differential.</summary>
    public IReadOnlyList<string> Files
    {
        get => _logDetails?.Value.Files ?? _files;
        internal set => _files = value;
    }

    private IReadOnlyList<string> _files = Array.Empty<string>();

    /// <summary>The files of the full backup read: the point's own, or those of the base full of a differential.</summary>
    public IReadOnlyList<string> FullFiles { get; internal set; } = Array.Empty<string>();

    /// <summary>For a differential, its own files (one may also hold the full).</summary>
    public IReadOnlyList<string> DifferentialFiles { get; internal set; } = Array.Empty<string>();

    /// <summary>The size on disk of each file of <see cref="Files"/> found.</summary>
    public IReadOnlyDictionary<string, long> FileSizes
    {
        get => _logDetails?.Value.FileSizes ?? _fileSizes;
        internal set => _fileSizes = value;
    }

    private IReadOnlyDictionary<string, long> _fileSizes = new Dictionary<string, long>();

    /// <summary>
    /// The directory holding <see cref="Files"/>, when they are all in one. A log point has none: its files are given to
    /// the driver by their full paths (log backups are often kept apart from the full and differential ones).
    /// </summary>
    public string? Directory { get; internal set; }

    public NotRestorableReason Reason { get; internal set; }

    /// <summary>Detail of <see cref="Reason"/> (the file concerned...).</summary>
    public string? Detail { get; internal set; }

    public bool IsRestorable => Reason == NotRestorableReason.None;

    public string Describe() => Reason switch
    {
        NotRestorableReason.None => Kind == RestorePointKind.Log && Base is not null
            ? $"Restorable: {(Base.Kind == RestorePointKind.Differential ? "differential" : "full")} backup of {Base.FinishDate:yyyy-MM-dd HH:mm:ss} + {LogCount} log backup(s)"
            : "Restorable",
        NotRestorableReason.LogChainBroken => "No restorable full or differential backup is followed by log backups up to this one (a log backup is missing in between, or the chain starts before the oldest backup)",
        NotRestorableReason.LogBackupNotRestorable => $"A log backup to apply before this point cannot be read: {Detail}",
        NotRestorableReason.TooManyLogBackups => $"Too many log backups to apply ({Detail}): their names do not fit on FastTransfer's command line. Choose a point closer to a full or differential backup",
        NotRestorableReason.LaterLogBackupInSameFile => $"Its files also hold a later log backup ({Detail}), which would be applied too: the last log backup of a file can be chosen, or one in a file of its own",
        NotRestorableReason.OtherDatabaseLineage => "Backup of another database with the same name (restored or recreated)",
        NotRestorableReason.NotOnDisk => "Not a disk backup (URL, tape or third-party tool)",
        NotRestorableReason.FileMissing => $"File not found: {Detail}",
        NotRestorableReason.FileOverwritten => $"File overwritten by a later backup: {Detail}",
        NotRestorableReason.FileOlderThanBackup => $"File older than the backup, not this backup: {Detail}",
        NotRestorableReason.Damaged => "Backup marked damaged in msdb",
        NotRestorableReason.Encrypted => Detail == "TDE"
            ? "TDE database: reading it needs the certificate, not supported yet"
            : "Encrypted backup: certificates are not supported yet",
        NotRestorableReason.BaseFullMissing => "The full backup of this differential is not in msdb",
        NotRestorableReason.BaseFullNotRestorable => $"Its full backup is not restorable: {Detail}",
        NotRestorableReason.NewerBackupInSameFile => $"The same file holds a newer backup, which FastTransfer would read instead: {Detail}",
        NotRestorableReason.OtherDatabaseInSameFile => $"The same file also holds a backup of another database: {Detail}",
        NotRestorableReason.FilesInSeveralDirectories => "The full and differential files are in different directories (not supported by FastTransfer yet)",
        _ => Reason.ToString(),
    };
}
