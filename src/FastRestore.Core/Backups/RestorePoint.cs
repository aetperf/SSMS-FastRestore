using System;
using System.Collections.Generic;

namespace FastRestore.Core.Backups;

public enum RestorePointKind
{
    Full,
    Differential,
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
}

/// <summary>A version of the database that FastTransfer can read: a full backup, or a differential with its full.</summary>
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

    public RestorePointKind Kind => Set.IsDifferential ? RestorePointKind.Differential : RestorePointKind.Full;

    public DateTime FinishDate => Set.FinishDate;

    /// <summary>Every file FastTransfer reads, full first: all stripes of the full, then of the differential.</summary>
    public IReadOnlyList<string> Files { get; internal set; } = Array.Empty<string>();

    /// <summary>The files of the full backup read: the point's own, or those of the base full of a differential.</summary>
    public IReadOnlyList<string> FullFiles { get; internal set; } = Array.Empty<string>();

    /// <summary>For a differential, its own files (one may also hold the full).</summary>
    public IReadOnlyList<string> DifferentialFiles { get; internal set; } = Array.Empty<string>();

    /// <summary>The size on disk of each file of <see cref="Files"/> found.</summary>
    public IReadOnlyDictionary<string, long> FileSizes { get; internal set; } = new Dictionary<string, long>();

    /// <summary>The directory holding <see cref="Files"/>, when they are all in one.</summary>
    public string? Directory { get; internal set; }

    public NotRestorableReason Reason { get; internal set; }

    /// <summary>Detail of <see cref="Reason"/> (the file concerned...).</summary>
    public string? Detail { get; internal set; }

    public bool IsRestorable => Reason == NotRestorableReason.None;

    public string Describe() => Reason switch
    {
        NotRestorableReason.None => "Restorable",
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
