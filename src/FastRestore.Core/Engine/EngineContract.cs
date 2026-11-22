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

    public string ToJson() => Json.Write(this);

    public static TablesResult FromJson(string json) => Json.Read<TablesResult>(json);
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
