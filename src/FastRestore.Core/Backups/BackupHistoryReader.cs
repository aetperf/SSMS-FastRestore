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
