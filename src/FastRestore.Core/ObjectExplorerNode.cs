using System;
using System.Collections.Generic;

namespace FastRestore.Core;

public enum NodeKind
{
    Unknown,
    Server,

    /// <summary>The Databases folder of a server: restore tables from backup files the user picks.</summary>
    Databases,
    Database,
    Table,
}

/// <summary>What FastRestore needs to know about the Object Explorer node the user right-clicked.</summary>
public sealed class ObjectExplorerNode
{
    private ObjectExplorerNode(NodeKind kind, string? server, string? database, string? schema, string? table)
    {
        Kind = kind;
        Server = server;
        Database = database;
        Schema = schema;
        Table = table;
    }

    public NodeKind Kind { get; }

    public string? Server { get; }

    public string? Database { get; }

    public string? Schema { get; }

    public string? Table { get; }

    public static ObjectExplorerNode Unknown { get; } = new(NodeKind.Unknown, null, null, null, null);

    /// <summary>
    /// Reads a node from its navigation context (an SMO URN). The node is a table or a database only when the URN
    /// ends there; a folder, a column or any other child of a table is <see cref="NodeKind.Unknown"/>.
    /// </summary>
    public static ObjectExplorerNode FromNavigationContext(string? navigationContext)
    {
        if (string.IsNullOrWhiteSpace(navigationContext)) return Unknown;

        IReadOnlyList<UrnSegment> segments;
        try
        {
            segments = Urn.Parse(navigationContext!);
        }
        catch (FormatException)
        {
            return Unknown;
        }

        string? server = segments.Count > 0 && Is(segments[0], "Server") ? segments[0]["Name"] : null;
        if (server is null) return Unknown;

        if (segments.Count == 1) return new ObjectExplorerNode(NodeKind.Server, server, null, null, null);

        // The Databases folder: Server[...]/DatabasesFolder, or Server[...]/Folder[@Name='Databases' ...]
        if (segments.Count == 2 && (Is(segments[1], "DatabasesFolder") ||
                                    (Is(segments[1], "Folder") && (IsName(segments[1]["Name"], "Databases") || IsName(segments[1]["Type"], "Databases")))))
            return new ObjectExplorerNode(NodeKind.Databases, server, null, null, null);

        if (!Is(segments[1], "Database")) return Unknown;
        string? database = segments[1]["Name"];
        if (database is null) return Unknown;

        if (segments.Count == 2) return new ObjectExplorerNode(NodeKind.Database, server, database, null, null);

        if (segments.Count == 3 && Is(segments[2], "Table"))
        {
            string? table = segments[2]["Name"];
            string? schema = segments[2]["Schema"];
            if (table is not null && schema is not null)
                return new ObjectExplorerNode(NodeKind.Table, server, database, schema, table);
        }

        return Unknown;
    }

    private static bool Is(UrnSegment segment, string type) =>
        string.Equals(segment.Type, type, StringComparison.OrdinalIgnoreCase);

    private static bool IsName(string? value, string name) => string.Equals(value, name, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The same server node with the database of the backups the user picked (Databases folder): what the restore reads,
    /// named like a database node.
    /// </summary>
    public ObjectExplorerNode WithDatabase(string database) => new(Kind, Server, database, null, null);

    public override string ToString() => Kind switch
    {
        NodeKind.Table => $"{Server} / {Database} / {Schema}.{Table}",
        NodeKind.Database => $"{Server} / {Database}",
        NodeKind.Databases => Database is null ? $"{Server} / backup files" : $"{Server} / backup files of {Database}",
        NodeKind.Server => Server ?? string.Empty,
        _ => "(unknown)",
    };
}
