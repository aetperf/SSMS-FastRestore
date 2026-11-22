using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace FastRestore.Core.Sql;

/// <summary>
/// A column of the restored table: as the backup holds it (ArpeMSBackup: field name, <c>ARPEMSBACKUP:type</c>,
/// nullability), or a non-persisted computed column recreated from the live table (see <see cref="ComputedColumns"/>).
/// </summary>
public sealed class BackupColumn
{
    public BackupColumn(string name, string sqlType, bool nullable)
    {
        Name = name;
        SqlType = sqlType;
        Nullable = nullable;
    }

    private BackupColumn(string name, string definition)
    {
        Name = name;
        SqlType = string.Empty;
        ComputedDefinition = definition;
    }

    /// <summary>A computed column with its definition, as <c>sys.computed_columns</c> gives it.</summary>
    public static BackupColumn Computed(string name, string definition) => new(name, definition);

    public string Name { get; }

    /// <summary>SQL Server type as the driver spells it: <c>int</c>, <c>decimal(10,2)</c>, <c>nvarchar(max)</c>...</summary>
    public string SqlType { get; }

    public bool Nullable { get; }

    /// <summary>For a computed column, its expression; null for a column the backup holds.</summary>
    public string? ComputedDefinition { get; }

    public bool IsComputed => ComputedDefinition is not null;
}

/// <summary>
/// The SQL Server types a restored column may have. The type text comes from the backup: it is written into the
/// DDL only when it matches one of these patterns exactly, never as is.
/// </summary>
public static class SqlTypes
{
    private static readonly Regex[] Allowed =
    {
        Pattern(@"bigint|int|smallint|tinyint|bit|money|smallmoney|real|date|datetime|smalldatetime|uniqueidentifier|text|ntext|image|xml|sql_variant|geography|geometry|hierarchyid"),
        Pattern(@"(decimal|numeric)(\(\s*\d{1,2}\s*(,\s*\d{1,2}\s*)?\))?"),
        Pattern(@"float(\(\s*\d{1,2}\s*\))?"),
        Pattern(@"(datetime2|datetimeoffset|time)(\(\s*[0-7]\s*\))?"),
        Pattern(@"(char|nchar|binary)(\(\s*\d{1,4}\s*\))?"),
        Pattern(@"(varchar|nvarchar|varbinary)(\(\s*(\d{1,4}|max)\s*\))?"),
        Pattern(@"vector\(\s*\d{1,4}\s*\)"),
    };

    private static readonly Regex TypedXml = Pattern(@"xml\s*\(.*\)");
    private static readonly Regex RowVersion = Pattern(@"rowversion|timestamp");

    private static Regex Pattern(string body) => new("^(" + body + ")$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The type to create, or null when FastRestore cannot create this type.</summary>
    public static string? TargetType(string? sourceType)
    {
        if (string.IsNullOrWhiteSpace(sourceType)) return null;
        string type = sourceType!.Trim();

        // A rowversion cannot receive values: its 8 bytes are kept as binary(8).
        if (RowVersion.IsMatch(type)) return "binary(8)";

        // Typed xml: the schema collection may not exist in the target database.
        if (TypedXml.IsMatch(type)) return "xml";

        return Allowed.Any(r => r.IsMatch(type)) ? type.ToLowerInvariant() : null;
    }
}

public static class TableDdl
{
    public const string SourcePropertyName = "FastRestore.Source";

    /// <summary>
    /// <c>CREATE TABLE</c> of a heap with the backup's columns, failing if the name is taken, and the
    /// <c>FastRestore.Source</c> extended property describing where the rows come from.
    /// </summary>
    /// <param name="filegroup">The filegroup of the table (and of its LOB data); null or <see cref="TableStorage.DefaultFilegroup"/> for the default one.</param>
    /// <param name="compression">ROW or PAGE compress the heap; Columnstore adds the clustered columnstore index <c>i0</c> in the same
    /// transaction, before any row is loaded: FastTransfer then bulk loads into it (ArpeMSSQL sub-batches of 1,000,000 rows, above the
    /// 102,400 rows that go straight to compressed rowgroups).</param>
    public static string CreateHeap(string schema, string table, IReadOnlyList<BackupColumn> columns, string sourceDescription,
        string? filegroup = null, TableCompression compression = TableCompression.None)
    {
        if (columns.Count == 0) throw new ArgumentException("The table has no column.", nameof(columns));

        var unsupported = columns.Where(c => !c.IsComputed && SqlTypes.TargetType(c.SqlType) is null).Select(c => $"{c.Name} ({c.SqlType})").ToList();
        if (unsupported.Count > 0) throw new NotSupportedException("Column types not supported: " + string.Join(", ", unsupported));

        string name = SqlIdentifier.Quote(schema, table);
        var sql = new StringBuilder();
        sql.AppendLine("SET XACT_ABORT ON;");
        sql.AppendLine("BEGIN TRANSACTION;");
        sql.Append("IF OBJECT_ID(").Append(SqlIdentifier.Literal(name)).AppendLine(") IS NOT NULL");
        sql.Append("    THROW 50001, ").Append(SqlIdentifier.Literal($"{name} already exists.")).AppendLine(", 1;");
        sql.Append("CREATE TABLE ").Append(name).AppendLine(" (");
        for (int i = 0; i < columns.Count; i++)
        {
            BackupColumn c = columns[i];
            sql.Append("    ").Append(SqlIdentifier.Quote(c.Name)).Append(' ');
            if (c.IsComputed)
            {
                // The expression SQL Server itself stored for the live table, with its outer parentheses.
                sql.Append("AS ").Append(c.ComputedDefinition);
            }
            else
            {
                sql.Append(SqlTypes.TargetType(c.SqlType)).Append(c.Nullable ? " NULL" : " NOT NULL");
            }

            sql.AppendLine(i < columns.Count - 1 ? "," : string.Empty);
        }

        sql.Append(")");
        string? fg = TableStorage.FilegroupOrNull(filegroup);
        if (fg is not null)
        {
            sql.Append(" ON ").Append(SqlIdentifier.Quote(fg));
            if (TableStorage.HasLobColumns(columns)) sql.Append(" TEXTIMAGE_ON ").Append(SqlIdentifier.Quote(fg));
        }

        if (compression is TableCompression.Row or TableCompression.Page)
            sql.Append(" WITH (DATA_COMPRESSION = ").Append(compression == TableCompression.Row ? "ROW" : "PAGE").Append(")");
        sql.AppendLine(";");
        if (compression == TableCompression.Columnstore) sql.AppendLine(TableStorage.CreateColumnstore(schema, table, filegroup));
        string description = sourceDescription.Length > 3500 ? sourceDescription.Substring(0, 3500) : sourceDescription;
        sql.Append("EXEC sys.sp_addextendedproperty @name = ").Append(SqlIdentifier.Literal(SourcePropertyName))
            .Append(", @value = ").Append(SqlIdentifier.Literal(description))
            .Append(", @level0type = N'SCHEMA', @level0name = ").Append(SqlIdentifier.Literal(schema))
            .Append(", @level1type = N'TABLE', @level1name = ").Append(SqlIdentifier.Literal(table)).AppendLine(";");
        sql.AppendLine("COMMIT TRANSACTION;");
        return sql.ToString();
    }

    /// <summary>Drops a table FastRestore created, only if it still carries its <c>FastRestore.Source</c> property.</summary>
    public static string DropCreated(string schema, string table)
    {
        string name = SqlIdentifier.Quote(schema, table);
        return "IF EXISTS (SELECT 1 FROM sys.extended_properties AS ep WHERE ep.class = 1 AND ep.minor_id = 0" +
               " AND ep.major_id = OBJECT_ID(" + SqlIdentifier.Literal(name) + ") AND ep.name = " + SqlIdentifier.Literal(SourcePropertyName) + ")\n" +
               "    DROP TABLE " + name + ";";
    }

    /// <summary>Counts the objects named <c>@name</c> in schema <c>@schema</c> (any type: table, view, synonym...).</summary>
    public const string ObjectExists = "SELECT COUNT(*) FROM sys.objects WHERE schema_id = SCHEMA_ID(@schema) AND name = @name;";
}
