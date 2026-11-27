using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FastRestore.Core.Backups;
using FastRestore.Core.Engine;
using FastRestore.Core.FastTransfer;
using FastRestore.Core.Restore;
using FastRestore.Core.Sql;

namespace FastRestore.UI;

/// <summary>What the wizard needs from SSMS and the machine; implemented by the VSIX.</summary>
public interface IRestoreBackend
{
    /// <summary>Why the wizard cannot run at all (FastTransfer missing, unsupported authentication...); null when it can.</summary>
    string? SetupProblem { get; }

    /// <summary>The FastTransfer installation checked when the wizard opened.</summary>
    FastTransferInstallation? FastTransfer { get; }

    /// <summary>The source: the Object Explorer node's instance (as SSMS names it) and database, the default target.</summary>
    RestoreTarget Source { get; }

    /// <summary>A warning when SSMS does not run on the SQL Server machine; null otherwise.</summary>
    Task<string?> GetRemoteWarningAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<RestorePoint>> LoadRestorePointsAsync(CancellationToken cancellationToken);

    // ---- The source's live table ----

    /// <summary>Rows of the live table (heap or clustered index), to choose the parallel method; null when unknown.</summary>
    Task<long?> LiveRowCountAsync(string schema, string table, CancellationToken cancellationToken);

    /// <summary>The columns of the live table, in order, with their computed definitions; empty when it no longer exists.</summary>
    Task<IReadOnlyList<LiveColumn>> LiveColumnsAsync(string schema, string table, CancellationToken cancellationToken);

    // ---- The backup ----

    /// <summary>The table's columns as the backup holds them, read by FastRestore.Engine.</summary>
    /// <param name="progress">The first open of a backup indexes it: how far, from the engine.</param>
    Task<SchemaResult> ReadBackupSchemaAsync(RestorePoint point, string schema, string table, IProgress<IndexProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Every user table of the backup at that point, with its statistics and columns (ArpeMSBackup 0.4.0+).</summary>
    Task<TablesResult> ListBackupTablesAsync(RestorePoint point, IProgress<IndexProgress>? progress, CancellationToken cancellationToken);

    /// <summary>The database files a backup set holds (msdb).</summary>
    Task<IReadOnlyList<DatabaseFileRecord>> BackupFilesAsync(BackupSetRecord set, CancellationToken cancellationToken);

    // ---- The target (Windows authentication) ----

    /// <summary>The databases of an instance a restore can write to; throws when the instance cannot be reached.</summary>
    Task<IReadOnlyList<string>> ListDatabasesAsync(string server, CancellationToken cancellationToken);

    /// <summary>The schemas of the target database.</summary>
    Task<IReadOnlyList<string>> ListSchemasAsync(RestoreTarget target, CancellationToken cancellationToken);

    /// <summary>The filegroups of the target database a table can be created on (rows, writable), the default one first.</summary>
    Task<IReadOnlyList<string>> ListFilegroupsAsync(RestoreTarget target, CancellationToken cancellationToken);

    /// <summary>True when an object of that name exists in that schema of the target database.</summary>
    Task<bool> ObjectExistsAsync(RestoreTarget target, string schema, string name, CancellationToken cancellationToken);

    /// <summary>The objects of the target database, to check the target names.</summary>
    Task<IReadOnlyList<ExistingObject>> ExistingObjectsAsync(RestoreTarget target, CancellationToken cancellationToken);

    Task ExecuteSqlAsync(RestoreTarget target, string sql, CancellationToken cancellationToken);

    /// <summary>Runs FastTransfer; each line of its output goes to <paramref name="output"/>. Returns its exit code.</summary>
    Task<int> RunFastTransferAsync(IReadOnlyList<string> arguments, string logFile, Action<string> output, CancellationToken cancellationToken);

    string LogDirectory { get; }

    void OpenOptions();

    /// <summary>Writes the summary of a restore to Output › FastRestore.</summary>
    void Report(string summary);

    /// <summary>The versions and the FastTransfer found, for the About window; no server nor database name.</summary>
    FastRestore.Core.AboutInfo About();
}
