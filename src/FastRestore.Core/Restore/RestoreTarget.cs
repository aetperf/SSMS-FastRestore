using System;

namespace FastRestore.Core.Restore;

/// <summary>Where restored tables go: an instance (as SSMS names it) and a database. By default the source's.</summary>
public sealed class RestoreTarget : IEquatable<RestoreTarget>
{
    public RestoreTarget(string server, string database)
    {
        Server = server ?? throw new ArgumentNullException(nameof(server));
        Database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public string Server { get; }

    public string Database { get; }

    /// <summary>The instance as FastTransfer's <c>--targetserver</c> takes it.</summary>
    public string FastTransferServer => FastTransfer.ServerNames.ForFastTransfer(Server);

    public bool SameServer(string server) =>
        string.Equals(FastTransfer.ServerNames.ForFastTransfer(Server), FastTransfer.ServerNames.ForFastTransfer(server), StringComparison.OrdinalIgnoreCase);

    public bool Equals(RestoreTarget? other) =>
        other is not null && SameServer(other.Server) && string.Equals(Database, other.Database, StringComparison.OrdinalIgnoreCase);

    public override bool Equals(object? obj) => Equals(obj as RestoreTarget);

    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(FastTransfer.ServerNames.ForFastTransfer(Server) + "|" + Database);

    public override string ToString() => $"{Server} / {Database}";

    /// <summary>The databases a restore can write to: online, writable, accessible, not a system one.</summary>
    public const string DatabasesQuery = @"
SELECT d.name FROM sys.databases AS d
WHERE d.database_id > 4 AND d.state = 0 AND d.is_read_only = 0 AND HAS_DBACCESS(d.name) = 1
ORDER BY d.name;";

    /// <summary>The schemas a table can be created in (not sys, INFORMATION_SCHEMA, guest nor the fixed role schemas).</summary>
    public const string SchemasQuery = @"
SELECT s.name FROM sys.schemas AS s
WHERE s.schema_id < 16384 AND s.name NOT IN (N'sys', N'INFORMATION_SCHEMA', N'guest')
ORDER BY s.name;";
}
