using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FastRestore.Core.Engine;
using FastRestore.Core.Sql;

namespace FastRestore.Core.Restore;

public enum TargetState
{
    /// <summary>No object has that name.</summary>
    Free,

    /// <summary>A table FastRestore created (it carries <c>FastRestore.Source</c>): may be overwritten if asked.</summary>
    ExistsFromFastRestore,

    /// <summary>An object FastRestore did not create: never overwritten.</summary>
    ExistsOther,

    /// <summary>The target schema does not exist in the target database.</summary>
    SchemaMissing,

    /// <summary>The source table itself (same database, schema and name: an empty suffix): never a target.</summary>
    SameAsSource,
}

/// <summary>An object of the target database, from <see cref="RestoreTargets.ExistingObjectsQuery"/>.</summary>
public sealed class ExistingObject
{
    public ExistingObject(string schema, string name, bool fromFastRestore)
    {
        Schema = schema;
        Name = name;
        FromFastRestore = fromFastRestore;
    }

    public string Schema { get; }

    public string Name { get; }

    public bool FromFastRestore { get; }
}

public static class RestoreTargets
{
    /// <summary>Every schema-scoped object of the database, and whether FastRestore created it.</summary>
    public const string ExistingObjectsQuery = @"
SELECT s.name, o.name,
       CASE WHEN EXISTS (SELECT 1 FROM sys.extended_properties AS ep
                         WHERE ep.class = 1 AND ep.major_id = o.object_id AND ep.minor_id = 0 AND ep.name = N'" + TableDdl.SourcePropertyName + @"')
            THEN 1 ELSE 0 END AS from_fastrestore
FROM sys.objects AS o
JOIN sys.schemas AS s ON s.schema_id = o.schema_id
WHERE o.parent_object_id = 0;";

    public static TargetState StateOf(string schema, string name, IReadOnlyList<ExistingObject> existing)
    {
        ExistingObject? found = existing.FirstOrDefault(o =>
            string.Equals(o.Schema, schema, StringComparison.OrdinalIgnoreCase) && string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase));
        if (found is null) return TargetState.Free;
        return found.FromFastRestore ? TargetState.ExistsFromFastRestore : TargetState.ExistsOther;
    }

    /// <summary>
    /// The columns of a backup table for <see cref="TableDdl.CreateHeap"/>: the stored ones with their type, the
    /// non-persisted computed ones with their definition from the backup (a persisted one is stored: a regular column).
    /// </summary>
    public static IReadOnlyList<BackupColumn> ColumnsOf(BackupTable table)
    {
        var columns = new List<BackupColumn>();
        foreach (BackupTableColumn c in table.Columns)
        {
            if (c.Computed && !c.Persisted)
            {
                if (!string.IsNullOrWhiteSpace(c.Definition)) columns.Add(BackupColumn.Computed(c.Name, c.Definition!));
                continue;
            }

            columns.Add(new BackupColumn(c.Name, c.Type, c.Nullable));
        }

        return columns;
    }

    /// <summary>Why this table cannot be restored, or null.</summary>
    public static string? Problem(BackupTable table)
    {
        if (!string.IsNullOrEmpty(table.Error)) return table.Error;
        if (!string.IsNullOrEmpty(table.UnsupportedColumns)) return "Columns the backup driver cannot read: " + table.UnsupportedColumns;
        var unsupported = table.Columns.Where(c => !(c.Computed && !c.Persisted) && SqlTypes.TargetType(c.Type) is null).Select(c => $"{c.Name} ({c.Type})").ToList();
        return unsupported.Count == 0 ? null : "Column types not supported: " + string.Join(", ", unsupported);
    }

    /// <summary>
    /// <c>--degree</c> for each FastTransfer when <paramref name="parallelTables"/> run together: <c>-N</c> is cores / N,
    /// so the tables share the cores instead of each taking half of them.
    /// </summary>
    public static int Degree(int parallelTables) => parallelTables <= 1 ? -2 : -Math.Min(parallelTables * 2, 64);
}

public static class Sizes
{
    /// <summary>8 KB pages as SSMS shows sizes: <c>456 KB</c>, <c>31.5 MB</c>, <c>2.01 GB</c>.</summary>
    public static string Pages(long pages) => Bytes(pages * 8192);

    public static string Bytes(long bytes)
    {
        string[] units = { "bytes", "KB", "MB", "GB", "TB" };
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        if (unit == 0) return $"{bytes:N0} bytes";
        string format = value >= 100 ? "N0" : value >= 10 ? "N1" : "N2";
        return value.ToString(format, CultureInfo.CurrentCulture) + " " + units[unit];
    }
}
