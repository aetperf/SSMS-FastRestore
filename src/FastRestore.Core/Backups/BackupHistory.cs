using System;

namespace FastRestore.Core.Backups;

/// <summary>A row of <c>msdb.dbo.backupset</c>.</summary>
public sealed class BackupSetRecord
{
    public string DatabaseName { get; set; } = string.Empty;

    /// <summary><c>backup_set_id</c>: msdb's insertion order, which settles backups finished in the same second.</summary>
    public int SetId { get; set; }

    public Guid BackupSetUuid { get; set; }

    public Guid DatabaseGuid { get; set; }

    /// <summary><c>D</c> full, <c>I</c> differential, <c>L</c> log, <c>F</c>/<c>G</c>/<c>P</c>/<c>Q</c> file and partial.</summary>
    public char Type { get; set; }

    public bool IsCopyOnly { get; set; }

    /// <summary>For a differential: the <see cref="BackupSetUuid"/> of its base full backup.</summary>
    public Guid? DifferentialBaseGuid { get; set; }

    /// <summary>Server local time, as msdb stores it.</summary>
    public DateTime FinishDate { get; set; }

    /// <summary>Position of the set in its media (1 = first; <c>WITH INIT</c> rewrites from 1).</summary>
    public int Position { get; set; }

    public int MediaSetId { get; set; }

    public bool IsDamaged { get; set; }

    /// <summary><c>BACKUP ... WITH ENCRYPTION</c> (<c>key_algorithm</c> set).</summary>
    public bool IsEncrypted { get; set; }

    public long? CompressedSize { get; set; }

    /// <summary>Size of the backup before compression.</summary>
    public long? BackupSize { get; set; }

    /// <summary>The server that took the backup (<c>server_name</c>).</summary>
    public string? ServerName { get; set; }

    /// <summary><c>major.minor.build</c> of the SQL Server that took the backup.</summary>
    public string? SoftwareVersion { get; set; }

    public DateTime? StartDate { get; set; }

    /// <summary>Known from the file itself (backup files picked by the user: msdb's sizes are not there).</summary>
    public bool? Compressed { get; set; }

    public bool IsCompressed => Compressed ?? (CompressedSize is long c && BackupSize is long b && c < b);

    public bool IsFull => Type == 'D';

    public bool IsDifferential => Type == 'I';

    public bool IsLog => Type == 'L';

    /// <summary>
    /// <c>first_lsn</c> and <c>last_lsn</c>, as msdb's decimal number (VLF, block on 10 digits, slot on 5). A log backup
    /// holds the log from the first up to the last, and follows the one whose last LSN is its first. Null when unknown.
    /// </summary>
    public decimal? FirstLsn { get; set; }

    public decimal? LastLsn { get; set; }

    public override string ToString() => $"{DatabaseName} {Type} {FinishDate:yyyy-MM-dd HH:mm:ss} pos {Position}";
}

/// <summary>A row of <c>msdb.dbo.backupmediafamily</c>: one file (stripe or mirror copy) of a media set.</summary>
public sealed class MediaFamilyRecord
{
    public int MediaSetId { get; set; }

    /// <summary>Stripe number, 1..n.</summary>
    public int FamilySequenceNumber { get; set; }

    /// <summary>Mirror number, 0 when the backup is not mirrored.</summary>
    public int Mirror { get; set; }

    /// <summary>2 disk, 5 tape, 7 virtual device, 9 URL; null when msdb has none.</summary>
    public int? DeviceType { get; set; }

    public string PhysicalDeviceName { get; set; } = string.Empty;
}

/// <summary>A row of <c>msdb.dbo.backupfile</c>: a database file of a backup set.</summary>
public sealed class DatabaseFileRecord
{
    public string LogicalName { get; set; } = string.Empty;

    public string PhysicalName { get; set; } = string.Empty;

    /// <summary><c>D</c> data, <c>L</c> log, <c>F</c> full-text, <c>S</c> FILESTREAM / memory-optimized.</summary>
    public char FileType { get; set; }

    public string? FileGroup { get; set; }

    /// <summary>Size of the file in the database.</summary>
    public long FileSize { get; set; }

    /// <summary>What of it is in the backup.</summary>
    public long BackupSize { get; set; }

    public bool IsLog => FileType == 'L';
}

/// <summary>What the machine running FastTransfer sees of a backup file.</summary>
public sealed class BackupFileState
{
    public BackupFileState(bool exists, DateTime? lastWriteTime = null, long? length = null)
    {
        Exists = exists;
        LastWriteTime = lastWriteTime;
        Length = length;
    }

    public bool Exists { get; }

    /// <summary>Local time.</summary>
    public DateTime? LastWriteTime { get; }

    public long? Length { get; }

    public static BackupFileState Missing { get; } = new(false);
}

/// <summary>
/// The msdb queries for one database; parameter <c>@database</c>. Besides the database's own full and differential
/// backups, they read every backup written to the same files, whatever its database: a later backup can have
/// overwritten a file, or another one sits next to ours in it.
/// </summary>
public static class BackupHistoryQuery
{
    private const string MediaSets = @"
WITH own_files AS (
    SELECT DISTINCT mf.physical_device_name
    FROM msdb.dbo.backupmediafamily AS mf
    JOIN msdb.dbo.backupset AS bs ON bs.media_set_id = mf.media_set_id
    WHERE bs.database_name = @database AND bs.type IN ('D', 'I')),
media_sets AS (
    SELECT DISTINCT mf.media_set_id
    FROM msdb.dbo.backupmediafamily AS mf
    WHERE mf.physical_device_name IN (SELECT physical_device_name FROM own_files))";

    /// <summary>The same history with the log backups of the database (and what else their files hold).</summary>
    public static string SetsWithLogs => Sets.Replace(OwnTypes, OwnTypesWithLogs);

    public static string FamiliesWithLogs => Families.Replace(OwnTypes, OwnTypesWithLogs);

    private const string OwnTypes = "bs.type IN ('D', 'I')";
    private const string OwnTypesWithLogs = "bs.type IN ('D', 'I', 'L')";

    public const string Sets = MediaSets + @"
SELECT bs.database_name, bs.backup_set_uuid, bs.database_guid, bs.type, bs.is_copy_only, bs.differential_base_guid,
       bs.backup_finish_date, bs.position, bs.media_set_id, bs.is_damaged,
       CASE WHEN bs.key_algorithm IS NULL THEN 0 ELSE 1 END AS is_encrypted, bs.compressed_backup_size, bs.backup_set_id,
       bs.backup_size, bs.server_name,
       CONCAT(bs.software_major_version, '.', bs.software_minor_version, '.', bs.software_build_version) AS software_version,
       bs.backup_start_date, bs.first_lsn, bs.last_lsn
FROM msdb.dbo.backupset AS bs
WHERE bs.backup_finish_date IS NOT NULL AND bs.media_set_id IN (SELECT media_set_id FROM media_sets)
ORDER BY bs.backup_set_id;";

    public const string Families = MediaSets + @"
SELECT mf.media_set_id, mf.family_sequence_number, ISNULL(mf.mirror, 0) AS mirror, mf.device_type, mf.physical_device_name
FROM msdb.dbo.backupmediafamily AS mf
WHERE mf.media_set_id IN (SELECT media_set_id FROM media_sets);";

    /// <summary>The database files a backup set holds; parameter <c>@set</c> = <c>backup_set_id</c>.</summary>
    public const string Files = @"
SELECT bf.logical_name, bf.physical_name, bf.file_type, bf.filegroup_name, bf.file_size, bf.backup_size
FROM msdb.dbo.backupfile AS bf
WHERE bf.backup_set_id = @set
ORDER BY bf.file_type, bf.file_number;";

    /// <summary>
    /// The live database: its GUID, to keep its own lineage, and whether it uses TDE (msdb records backup
    /// encryption, not TDE). One row, or none when the database no longer exists.
    /// </summary>
    public const string CurrentDatabase = @"
SELECT drs.database_guid, d.is_encrypted
FROM sys.databases AS d
JOIN sys.database_recovery_status AS drs ON drs.database_id = d.database_id
WHERE d.name = @database;";
}
