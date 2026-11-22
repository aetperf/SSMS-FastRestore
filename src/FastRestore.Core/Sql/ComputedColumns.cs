using System;
using System.Collections.Generic;
using System.Linq;

namespace FastRestore.Core.Sql;

/// <summary>A column of the live table, from <see cref="ComputedColumns.LiveColumnsQuery"/>.</summary>
public sealed class LiveColumn
{
    public LiveColumn(string name, bool isComputed, bool isPersisted, string? definition)
    {
        Name = name;
        IsComputed = isComputed;
        IsPersisted = isPersisted;
        Definition = definition;
    }

    public string Name { get; }

    public bool IsComputed { get; }

    public bool IsPersisted { get; }

    /// <summary><c>sys.computed_columns.definition</c>, with its outer parentheses.</summary>
    public string? Definition { get; }
}

/// <summary>
/// A non-persisted computed column is not stored in the data pages, so a backup does not hold it and the driver does
/// not return it. FastRestore recreates it from the live table's definition, at its place among the columns of the
/// backup. A persisted computed column is stored: it comes back with its values, as a regular column.
/// </summary>
public static class ComputedColumns
{
    /// <summary>The columns of a table, in order; parameter <c>@name</c> = <c>[schema].[table]</c>.</summary>
    public const string LiveColumnsQuery = @"
SELECT c.name, c.is_computed, ISNULL(cc.is_persisted, 0) AS is_persisted, cc.definition
FROM sys.columns AS c
LEFT JOIN sys.computed_columns AS cc ON cc.object_id = c.object_id AND cc.column_id = c.column_id
WHERE c.object_id = OBJECT_ID(@name)
ORDER BY c.column_id;";

    /// <summary>
    /// The backup's columns with the live table's non-persisted computed columns inserted, each right after the column
    /// that precedes it in the live table (or first). Computed columns the backup already holds are left as they are.
    /// </summary>
    public static IReadOnlyList<BackupColumn> Merge(IReadOnlyList<BackupColumn> backup, IReadOnlyList<LiveColumn> live)
    {
        var result = backup.ToList();
        var names = new HashSet<string>(backup.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < live.Count; i++)
        {
            LiveColumn column = live[i];
            if (!column.IsComputed || column.IsPersisted || string.IsNullOrWhiteSpace(column.Definition) || names.Contains(column.Name)) continue;

            int position = 0;
            for (int j = i - 1; j >= 0; j--)
            {
                int index = result.FindIndex(c => string.Equals(c.Name, live[j].Name, StringComparison.OrdinalIgnoreCase));
                if (index >= 0)
                {
                    position = index + 1;
                    break;
                }
            }

            result.Insert(position, BackupColumn.Computed(column.Name, column.Definition!));
            names.Add(column.Name);
        }

        return result;
    }

    /// <summary>Only the columns the backup holds: for a second attempt when a computed column cannot be created.</summary>
    public static IReadOnlyList<BackupColumn> StoredOnly(IReadOnlyList<BackupColumn> columns) => columns.Where(c => !c.IsComputed).ToList();
}
