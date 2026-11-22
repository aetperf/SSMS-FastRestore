using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace FastRestore.Core.Sql;

public enum TableCompression
{
    None,
    Row,
    Page,

    /// <summary>A clustered columnstore index <c>i0</c>, created with the table, before the rows are loaded.</summary>
    Columnstore,
}

/// <summary>Where and how a restored table is stored: filegroup and compression.</summary>
public static class TableStorage
{
    /// <summary>The choices shown, in order.</summary>
    public static readonly string[] CompressionChoices = { "None", "ROW", "PAGE", "Columnstore" };

    /// <summary>The filegroup choice that creates the table on the default filegroup (no <c>ON</c> clause).</summary>
    public const string DefaultFilegroup = "(default filegroup)";

    public const string ColumnstoreIndexName = "i0";

    public static TableCompression ParseCompression(string? text) => text?.Trim().ToUpperInvariant() switch
    {
        "ROW" => TableCompression.Row,
        "PAGE" => TableCompression.Page,
        "COLUMNSTORE" => TableCompression.Columnstore,
        _ => TableCompression.None,
    };

    public static string Display(TableCompression compression) => CompressionChoices[(int)compression];

    /// <summary>The filegroups a table can be created on: rows filegroups, not read-only, the default one first.</summary>
    public const string FilegroupsQuery = @"
SELECT fg.name FROM sys.filegroups AS fg
WHERE fg.type = 'FG' AND fg.is_read_only = 0
ORDER BY fg.is_default DESC, fg.name;";

    /// <summary>The filegroup to name in the DDL, or null for the default one.</summary>
    public static string? FilegroupOrNull(string? filegroup) =>
        string.IsNullOrWhiteSpace(filegroup) || filegroup == DefaultFilegroup ? null : filegroup!.Trim();

    private static readonly Regex NotInColumnstore = new(
        @"^(text|ntext|image|xml(\s*\(.*\))?|sql_variant|hierarchyid|geometry|geography|vector\s*\(.*\))$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Lob = new(
        @"^((n?varchar|varbinary)\s*\(\s*max\s*\)|text|ntext|image|xml(\s*\(.*\))?|geometry|geography|hierarchyid|vector\s*\(.*\))$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Why a clustered columnstore index cannot be built on these columns (types SQL Server refuses in a columnstore:
    /// text, ntext, image, xml, sql_variant, CLR types, vector), or null when nothing prevents it.
    /// </summary>
    public static string? ColumnstoreProblem(IEnumerable<BackupColumn> columns)
    {
        var refused = columns.Where(c => !c.IsComputed && NotInColumnstore.IsMatch(c.SqlType.Trim())).Select(c => $"{c.Name} ({c.SqlType})").ToList();
        return refused.Count == 0 ? null : "Columnstore is not possible with " + string.Join(", ", refused);
    }

    /// <summary>The table has columns stored out of row (TEXTIMAGE_ON applies).</summary>
    public static bool HasLobColumns(IEnumerable<BackupColumn> columns) =>
        columns.Any(c => !c.IsComputed && Lob.IsMatch(SqlTypes.TargetType(c.SqlType) ?? c.SqlType));

    /// <summary>The clustered columnstore index <c>i0</c> of a restored table, on its filegroup.</summary>
    public static string CreateColumnstore(string schema, string table, string? filegroup)
    {
        string sql = $"CREATE CLUSTERED COLUMNSTORE INDEX {SqlIdentifier.Quote(ColumnstoreIndexName)} ON {SqlIdentifier.Quote(schema, table)}";
        string? fg = FilegroupOrNull(filegroup);
        return sql + (fg is null ? string.Empty : " ON " + SqlIdentifier.Quote(fg)) + ";";
    }
}
