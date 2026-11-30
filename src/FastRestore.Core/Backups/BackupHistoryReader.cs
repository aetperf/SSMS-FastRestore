using System;
using System.Data;

namespace FastRestore.Core.Backups;

/// <summary>Maps the rows of <see cref="BackupHistoryQuery"/>.</summary>
public static class BackupHistoryReader
{
    public static BackupSetRecord ReadSet(IDataRecord r) => new()
    {
        DatabaseName = r.GetString(0),
        BackupSetUuid = r.GetGuid(1),
        DatabaseGuid = r.IsDBNull(2) ? Guid.Empty : r.GetGuid(2),
        Type = r.GetString(3)[0],
        IsCopyOnly = !r.IsDBNull(4) && r.GetBoolean(4),
        DifferentialBaseGuid = r.IsDBNull(5) ? null : r.GetGuid(5),
        FinishDate = r.GetDateTime(6),
        Position = r.IsDBNull(7) ? 1 : Convert.ToInt32(r.GetValue(7)),
        MediaSetId = Convert.ToInt32(r.GetValue(8)),
        IsDamaged = !r.IsDBNull(9) && r.GetBoolean(9),
        IsEncrypted = Convert.ToInt32(r.GetValue(10)) == 1,
        CompressedSize = r.IsDBNull(11) ? null : Convert.ToInt64(r.GetValue(11)),
        SetId = Convert.ToInt32(r.GetValue(12)),
        BackupSize = r.FieldCount > 13 && !r.IsDBNull(13) ? Convert.ToInt64(r.GetValue(13)) : null,
        ServerName = r.FieldCount > 14 && !r.IsDBNull(14) ? r.GetString(14) : null,
        SoftwareVersion = r.FieldCount > 15 && !r.IsDBNull(15) ? r.GetString(15) : null,
        StartDate = r.FieldCount > 16 && !r.IsDBNull(16) ? r.GetDateTime(16) : null,
        FirstLsn = r.FieldCount > 17 && !r.IsDBNull(17) ? Convert.ToDecimal(r.GetValue(17)) : null,
        LastLsn = r.FieldCount > 18 && !r.IsDBNull(18) ? Convert.ToDecimal(r.GetValue(18)) : null,
    };

    public static DatabaseFileRecord ReadFile(IDataRecord r) => new()
    {
        LogicalName = r.IsDBNull(0) ? string.Empty : r.GetString(0),
        PhysicalName = r.IsDBNull(1) ? string.Empty : r.GetString(1),
        FileType = r.IsDBNull(2) ? 'D' : r.GetString(2)[0],
        FileGroup = r.IsDBNull(3) ? null : r.GetString(3),
        FileSize = r.IsDBNull(4) ? 0 : Convert.ToInt64(r.GetValue(4)),
        BackupSize = r.IsDBNull(5) ? 0 : Convert.ToInt64(r.GetValue(5)),
    };

    /// <summary>A row of <see cref="BackupHistoryQuery.CurrentDatabase"/>.</summary>
    public static (Guid? Guid, bool Tde) ReadCurrentDatabase(IDataRecord r) =>
        (r.IsDBNull(0) ? null : r.GetGuid(0), !r.IsDBNull(1) && r.GetBoolean(1));

    public static MediaFamilyRecord ReadFamily(IDataRecord r) => new()
    {
        MediaSetId = Convert.ToInt32(r.GetValue(0)),
        FamilySequenceNumber = Convert.ToInt32(r.GetValue(1)),
        Mirror = Convert.ToInt32(r.GetValue(2)),
        DeviceType = r.IsDBNull(3) ? null : Convert.ToInt32(r.GetValue(3)),
        PhysicalDeviceName = r.IsDBNull(4) ? string.Empty : r.GetString(4),
    };
}
