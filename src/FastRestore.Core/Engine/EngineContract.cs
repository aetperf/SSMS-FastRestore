using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace FastRestore.Core.Engine;

/// <summary>
/// The JSON FastRestore.Engine.exe writes on stdout. Version 1:
/// <c>FastRestore.Engine.exe schema --driver &lt;dll&gt; --license &lt;lic&gt; --dir &lt;directory&gt; --files &lt;a.bak;b.bak&gt; --schema &lt;s&gt; --table &lt;t&gt;</c>.
/// DataContractJsonSerializer is used on both sides: no JSON library loaded into SSMS.
/// </summary>
[DataContract]
public sealed class SchemaResult
{
    public const int CurrentVersion = 1;

    [DataMember(Name = "v", Order = 0)]
    public int Version { get; set; } = CurrentVersion;

    [DataMember(Name = "ok", Order = 1)]
    public bool Ok { get; set; }

    [DataMember(Name = "error", Order = 2, EmitDefaultValue = false)]
    public string? Error { get; set; }

    [DataMember(Name = "columns", Order = 3, EmitDefaultValue = false)]
    public SchemaColumn[]? Columns { get; set; }

    /// <summary>Schema metadata <c>ARPEMSBACKUP:backup_finish_date</c>: the version read.</summary>
    [DataMember(Name = "backupFinishDate", Order = 4, EmitDefaultValue = false)]
    public string? BackupFinishDate { get; set; }

    /// <summary>Schema metadata <c>ARPEMSBACKUP:backup_chain</c>.</summary>
    [DataMember(Name = "backupChain", Order = 5, EmitDefaultValue = false)]
    public string? BackupChain { get; set; }

    /// <summary>
    /// The driver was told never to apply the log backups among the files (<c>adbc.arpemsbackup.restore_log=false</c>, driver
    /// 0.8.0+) and took it: FastTransfer is given the same option, so it loads the table as it was read here.
    /// </summary>
    [DataMember(Name = "logKeptOut", Order = 6, EmitDefaultValue = false)]
    public bool LogKeptOut { get; set; }

    /// <summary>Log backups were to be applied (<c>restore_log=true</c>) and this driver cannot (older than 0.8.1): nothing was read.</summary>
    [DataMember(Name = "logNotApplied", Order = 7, EmitDefaultValue = false)]
    public bool LogNotApplied { get; set; }

    /// <summary>
    /// Log backups applied (<c>restore_log=true</c>, driver 0.8.1+): the LSN of the last log record read, as the driver
    /// writes it (<c>ARPEMSBACKUP:log_applied_lsn</c>, <c>0000002E:00000192:0001</c>). The table is read as of that record.
    /// </summary>
    [DataMember(Name = "logAppliedLsn", Order = 8, EmitDefaultValue = false)]
    public string? LogAppliedLsn { get; set; }

    public string ToJson()
    {
        using var stream = new MemoryStream();
        new DataContractJsonSerializer(typeof(SchemaResult)).WriteObject(stream, this);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static SchemaResult FromJson(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return (SchemaResult)new DataContractJsonSerializer(typeof(SchemaResult)).ReadObject(stream)!;
    }
}

/// <summary><c>FastRestore.Engine.exe tables</c>: the user tables of the backup (driver 0.4.0+, <c>arpemsbackup.table_stats</c>).</summary>
[DataContract]
public sealed class TablesResult
{
    [DataMember(Name = "v", Order = 0)]
    public int Version { get; set; } = SchemaResult.CurrentVersion;

    [DataMember(Name = "ok", Order = 1)]
    public bool Ok { get; set; }

    [DataMember(Name = "error", Order = 2, EmitDefaultValue = false)]
    public string? Error { get; set; }

    [DataMember(Name = "tables", Order = 3, EmitDefaultValue = false)]
    public BackupTable[]? Tables { get; set; }

    [DataMember(Name = "backupFinishDate", Order = 4, EmitDefaultValue = false)]
    public string? BackupFinishDate { get; set; }

    [DataMember(Name = "backupChain", Order = 5, EmitDefaultValue = false)]
    public string? BackupChain { get; set; }

    /// <summary>Something the user should know, the tables being listed all the same (statistics missing...).</summary>
    [DataMember(Name = "warning", Order = 6, EmitDefaultValue = false)]
    public string? Warning { get; set; }

    /// <summary>The tables come without rows and sizes.</summary>
    [DataMember(Name = "statsMissing", Order = 7, EmitDefaultValue = false)]
    public bool StatsMissing { get; set; }

    /// <summary>The driver has no catalog (older than 0.4.0): FastTransfer must be updated, or the option FastTransfer.exe set to a newer one.</summary>
    [DataMember(Name = "needsNewerDriver", Order = 8, EmitDefaultValue = false)]
    public bool NeedsNewerDriver { get; set; }

    /// <summary><see cref="SchemaResult.LogKeptOut"/>.</summary>
    [DataMember(Name = "logKeptOut", Order = 9, EmitDefaultValue = false)]
    public bool LogKeptOut { get; set; }

    /// <summary><see cref="SchemaResult.LogNotApplied"/>.</summary>
    [DataMember(Name = "logNotApplied", Order = 10, EmitDefaultValue = false)]
    public bool LogNotApplied { get; set; }

    /// <summary><see cref="SchemaResult.LogAppliedLsn"/>.</summary>
    [DataMember(Name = "logAppliedLsn", Order = 11, EmitDefaultValue = false)]
    public string? LogAppliedLsn { get; set; }

    public string ToJson() => Json.Write(this);

    public static TablesResult FromJson(string json) => Json.Read<TablesResult>(json);
}

/// <summary>
/// <c>FastRestore.Engine.exe sets</c>: the backup sets of backup files the user picked (driver 0.7.0+,
/// <c>adbc.arpemsbackup.open=sets</c>, <c>arpemsbackup.backup_sets</c>): what <c>RESTORE HEADERONLY</c> tells, without SQL Server.
/// </summary>
[DataContract]
public sealed class SetsResult
{
    [DataMember(Name = "v", Order = 0)]
    public int Version { get; set; } = SchemaResult.CurrentVersion;

    [DataMember(Name = "ok", Order = 1)]
    public bool Ok { get; set; }

    [DataMember(Name = "error", Order = 2, EmitDefaultValue = false)]
    public string? Error { get; set; }

    [DataMember(Name = "sets", Order = 3, EmitDefaultValue = false)]
    public BackupSetRow[]? Sets { get; set; }

    /// <summary>The driver cannot list the sets of files (older than 0.7.0): FastTransfer must be updated.</summary>
    [DataMember(Name = "needsNewerDriver", Order = 4, EmitDefaultValue = false)]
    public bool NeedsNewerDriver { get; set; }

    public string ToJson() => Json.Write(this);

    public static SetsResult FromJson(string json) => Json.Read<SetsResult>(json);
}

/// <summary>A row of <c>arpemsbackup.backup_sets</c>: a backup set of a media set, or a problem (files that cannot be read).</summary>
[DataContract]
public sealed class BackupSetRow
{
    /// <summary>1, 2... in the order listed; 0 for a problem.</summary>
    [DataMember(Name = "mediaSet", Order = 0)] public int MediaSet { get; set; }
    [DataMember(Name = "mediaSetId", Order = 1, EmitDefaultValue = false)] public string? MediaSetId { get; set; }
    [DataMember(Name = "familyCount", Order = 2, EmitDefaultValue = false)] public int? FamilyCount { get; set; }

    /// <summary>The files of the media set, full paths joined by <c>;</c>.</summary>
    [DataMember(Name = "files", Order = 3, EmitDefaultValue = false)] public string? Files { get; set; }

    /// <summary>The set in its media (<c>RESTORE HEADERONLY</c> Position); null for a media set with no set or a problem.</summary>
    [DataMember(Name = "position", Order = 4, EmitDefaultValue = false)] public int? Position { get; set; }

    /// <summary><c>full</c>, <c>copy-only full</c>, <c>differential</c>, <c>copy-only differential</c>, <c>log</c>...</summary>
    [DataMember(Name = "kind", Order = 5, EmitDefaultValue = false)] public string? Kind { get; set; }
    [DataMember(Name = "usable", Order = 6, EmitDefaultValue = false)] public bool Usable { get; set; }
    [DataMember(Name = "complete", Order = 7, EmitDefaultValue = false)] public bool Complete { get; set; }
    [DataMember(Name = "backupSetGuid", Order = 8, EmitDefaultValue = false)] public string? BackupSetGuid { get; set; }
    [DataMember(Name = "differentialBaseGuid", Order = 9, EmitDefaultValue = false)] public string? DifferentialBaseGuid { get; set; }
    [DataMember(Name = "familyGuid", Order = 10, EmitDefaultValue = false)] public string? FamilyGuid { get; set; }
    [DataMember(Name = "databaseName", Order = 11, EmitDefaultValue = false)] public string? DatabaseName { get; set; }
    [DataMember(Name = "serverName", Order = 12, EmitDefaultValue = false)] public string? ServerName { get; set; }

    /// <summary><c>yyyy-MM-dd HH:mm:ss</c>, local time of the server that took the backup.</summary>
    [DataMember(Name = "startDate", Order = 13, EmitDefaultValue = false)] public string? StartDate { get; set; }
    [DataMember(Name = "finishDate", Order = 14, EmitDefaultValue = false)] public string? FinishDate { get; set; }
    [DataMember(Name = "softwareVersion", Order = 15, EmitDefaultValue = false)] public string? SoftwareVersion { get; set; }
    [DataMember(Name = "absentFiles", Order = 16, EmitDefaultValue = false)] public int AbsentFiles { get; set; }
    [DataMember(Name = "problem", Order = 17, EmitDefaultValue = false)] public string? Problem { get; set; }

    /// <summary>FirstLSN and LastLSN as the driver writes them, <c>vlf:block:slot</c> in decimal (driver 0.8.0+).</summary>
    [DataMember(Name = "firstLsn", Order = 18, EmitDefaultValue = false)] public string? FirstLsn { get; set; }
    [DataMember(Name = "lastLsn", Order = 19, EmitDefaultValue = false)] public string? LastLsn { get; set; }
}

/// <summary>A user table of the backup with <c>sp_spaceused</c>'s figures (8 KB pages) and its columns in order.</summary>
[DataContract]
public sealed class BackupTable
{
    [DataMember(Name = "schema", Order = 0)] public string Schema { get; set; } = string.Empty;
    [DataMember(Name = "name", Order = 1)] public string Name { get; set; } = string.Empty;
    [DataMember(Name = "rows", Order = 2)] public long Rows { get; set; }
    [DataMember(Name = "reserved", Order = 3)] public long ReservedPages { get; set; }
    [DataMember(Name = "data", Order = 4)] public long DataPages { get; set; }
    [DataMember(Name = "index", Order = 5)] public long IndexPages { get; set; }
    [DataMember(Name = "unused", Order = 6)] public long UnusedPages { get; set; }
    [DataMember(Name = "partitions", Order = 7)] public int Partitions { get; set; }

    /// <summary><c>heap</c>, <c>clustered</c>, <c>clustered_columnstore</c>.</summary>
    [DataMember(Name = "storage", Order = 8)] public string Storage { get; set; } = string.Empty;

    /// <summary>JSON <c>[{"column":"j","type":"json"}]</c> of the columns the driver refuses; null when none.</summary>
    [DataMember(Name = "unsupported", Order = 9, EmitDefaultValue = false)] public string? UnsupportedColumns { get; set; }

    [DataMember(Name = "created", Order = 10, EmitDefaultValue = false)] public string? CreateDate { get; set; }
    [DataMember(Name = "modified", Order = 11, EmitDefaultValue = false)] public string? ModifyDate { get; set; }
    [DataMember(Name = "columns", Order = 12)] public BackupTableColumn[] Columns { get; set; } = new BackupTableColumn[0];

    /// <summary>Why the columns' types could not be read; null when they were.</summary>
    [DataMember(Name = "error", Order = 13, EmitDefaultValue = false)] public string? Error { get; set; }
}

[DataContract]
public sealed class BackupTableColumn
{
    [DataMember(Name = "name", Order = 0)] public string Name { get; set; } = string.Empty;

    /// <summary>The type of a table read (<c>ARPEMSBACKUP:type</c>); empty for a non-persisted computed column.</summary>
    [DataMember(Name = "type", Order = 1)] public string Type { get; set; } = string.Empty;

    [DataMember(Name = "nullable", Order = 2)] public bool Nullable { get; set; }
    [DataMember(Name = "identity", Order = 3, EmitDefaultValue = false)] public bool Identity { get; set; }
    [DataMember(Name = "computed", Order = 4, EmitDefaultValue = false)] public bool Computed { get; set; }
    [DataMember(Name = "persisted", Order = 5, EmitDefaultValue = false)] public bool Persisted { get; set; }
    [DataMember(Name = "definition", Order = 6, EmitDefaultValue = false)] public string? Definition { get; set; }
}

internal static class Json
{
    public static string Write<T>(T value)
    {
        using var stream = new MemoryStream();
        new DataContractJsonSerializer(typeof(T)).WriteObject(stream, value);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static T Read<T>(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream)!;
    }
}

[DataContract]
public sealed class SchemaColumn
{
    [DataMember(Name = "name", Order = 0)]
    public string Name { get; set; } = string.Empty;

    /// <summary>Field metadata <c>ARPEMSBACKUP:type</c>.</summary>
    [DataMember(Name = "type", Order = 1)]
    public string Type { get; set; } = string.Empty;

    [DataMember(Name = "nullable", Order = 2)]
    public bool Nullable { get; set; }
}
