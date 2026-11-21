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
