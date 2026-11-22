using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FastRestore.Core.Backups;
using FastRestore.Core.Engine;
using FastRestore.Core.FastTransfer;
using FastRestore.Core.Sql;

namespace FastRestore.UI;

/// <summary>What the wizard needs from SSMS and the machine; implemented by the VSIX.</summary>
public interface IRestoreBackend
{
    /// <summary>Why the wizard cannot run at all (FastTransfer missing, unsupported authentication...); null when it can.</summary>
    string? SetupProblem { get; }

    /// <summary>The FastTransfer installation checked when the wizard opened.</summary>
    FastTransferInstallation? FastTransfer { get; }

    /// <summary>The server as FastTransfer must be given it (<c>--targetserver</c>).</summary>
    string TargetServer { get; }

    string TargetDatabase { get; }

    /// <summary>A warning when SSMS does not run on the SQL Server machine; null otherwise.</summary>
    Task<string?> GetRemoteWarningAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<RestorePoint>> LoadRestorePointsAsync(CancellationToken cancellationToken);

    /// <summary>True when an object of that name exists in the schema of the target database.</summary>
    Task<bool> ObjectExistsAsync(string schema, string name, CancellationToken cancellationToken);

    /// <summary>Rows of the live table (heap or clustered index), to choose the parallel method; null when unknown.</summary>
    Task<long?> LiveRowCountAsync(string schema, string table, CancellationToken cancellationToken);

    /// <summary>The columns of the live table, in order, with their computed definitions; empty when it no longer exists.</summary>
    Task<IReadOnlyList<LiveColumn>> LiveColumnsAsync(string schema, string table, CancellationToken cancellationToken);

    /// <summary>The table's columns as the backup holds them, read by FastRestore.Engine.</summary>
    Task<SchemaResult> ReadBackupSchemaAsync(RestorePoint point, string schema, string table, CancellationToken cancellationToken);

    Task ExecuteSqlAsync(string sql, CancellationToken cancellationToken);

    /// <summary>Runs FastTransfer; each line of its output goes to <paramref name="output"/>. Returns its exit code.</summary>
    Task<int> RunFastTransferAsync(IReadOnlyList<string> arguments, string logFile, Action<string> output, CancellationToken cancellationToken);

    string LogDirectory { get; }

    void OpenOptions();
}
