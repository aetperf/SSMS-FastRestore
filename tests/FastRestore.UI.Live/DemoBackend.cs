using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FastRestore.Core.Backups;
using FastRestore.Core.Engine;
using FastRestore.Core.FastTransfer;
using FastRestore.Core.Restore;
using FastRestore.Core.Sql;
using FastRestore.UI;

namespace FastRestore.UI.Smoke;

/// <summary>
/// The real backend, for the README videos and screenshots: the FastTransfer output shown in the windows carries no
/// personal data (the license holder, the Windows profile path).
/// </summary>
internal sealed class DemoBackend : IRestoreBackend
{
    private static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static readonly Regex Holder = new(@"License for .+? validated", RegexOptions.CultureInvariant);

    private readonly IRestoreBackend _inner;

    public DemoBackend(IRestoreBackend inner) => _inner = inner;

    public static string Redact(string line) =>
        Holder.Replace(line.Replace(Profile, "%USERPROFILE%"), "License for <license holder> validated");

    public string? SetupProblem => _inner.SetupProblem;
    public FastTransferInstallation? FastTransfer => _inner.FastTransfer;
    public RestoreTarget Source => _inner.Source;
    public string LogDirectory => _inner.LogDirectory;

    public Task<string?> GetRemoteWarningAsync(CancellationToken cancellationToken) => _inner.GetRemoteWarningAsync(cancellationToken);
    public Task<IReadOnlyList<RestorePoint>> LoadRestorePointsAsync(bool withLogs, CancellationToken cancellationToken) => _inner.LoadRestorePointsAsync(withLogs, cancellationToken);
    public BackupFileBrowser FileBrowser => _inner.FileBrowser;
    public Task<SetsResult> ListBackupSetsAsync(IReadOnlyList<string> files, IProgress<IndexProgress>? progress, CancellationToken cancellationToken) =>
        _inner.ListBackupSetsAsync(files, progress, cancellationToken);
    public BackupFileState FileState(string path) => _inner.FileState(path);
    public void UseSourceDatabase(string database) => _inner.UseSourceDatabase(database);
    public Task<IReadOnlyList<string>> ServerDrivesAsync(CancellationToken cancellationToken) => _inner.ServerDrivesAsync(cancellationToken);
    public Task<IReadOnlyList<ServerFileEntry>> ServerDirectoryAsync(string path, CancellationToken cancellationToken) => _inner.ServerDirectoryAsync(path, cancellationToken);
    public Task<long?> LiveRowCountAsync(string schema, string table, CancellationToken cancellationToken) => _inner.LiveRowCountAsync(schema, table, cancellationToken);
    public Task<IReadOnlyList<LiveColumn>> LiveColumnsAsync(string schema, string table, CancellationToken cancellationToken) => _inner.LiveColumnsAsync(schema, table, cancellationToken);

    public Task<SchemaResult> ReadBackupSchemaAsync(RestorePoint point, string schema, string table, IProgress<IndexProgress>? progress, CancellationToken cancellationToken) =>
        _inner.ReadBackupSchemaAsync(point, schema, table, progress, cancellationToken);

    public Task<TablesResult> ListBackupTablesAsync(RestorePoint point, IProgress<IndexProgress>? progress, CancellationToken cancellationToken) =>
        _inner.ListBackupTablesAsync(point, progress, cancellationToken);

    public Task<IReadOnlyList<DatabaseFileRecord>> BackupFilesAsync(BackupSetRecord set, CancellationToken cancellationToken) => _inner.BackupFilesAsync(set, cancellationToken);
    public Task<IReadOnlyList<string>> ListDatabasesAsync(string server, CancellationToken cancellationToken) => _inner.ListDatabasesAsync(server, cancellationToken);
    public Task<IReadOnlyList<string>> ListSchemasAsync(RestoreTarget target, CancellationToken cancellationToken) => _inner.ListSchemasAsync(target, cancellationToken);
    public Task<IReadOnlyList<string>> ListFilegroupsAsync(RestoreTarget target, CancellationToken cancellationToken) => _inner.ListFilegroupsAsync(target, cancellationToken);
    public Task<bool> ObjectExistsAsync(RestoreTarget target, string schema, string name, CancellationToken cancellationToken) => _inner.ObjectExistsAsync(target, schema, name, cancellationToken);
    public Task<IReadOnlyList<ExistingObject>> ExistingObjectsAsync(RestoreTarget target, CancellationToken cancellationToken) => _inner.ExistingObjectsAsync(target, cancellationToken);
    public Task ExecuteSqlAsync(RestoreTarget target, string sql, CancellationToken cancellationToken) => _inner.ExecuteSqlAsync(target, sql, cancellationToken);

    public Task<int> RunFastTransferAsync(IReadOnlyList<string> arguments, string logFile, Action<string> output, CancellationToken cancellationToken) =>
        _inner.RunFastTransferAsync(arguments, logFile, line => output(Redact(line)), cancellationToken);

    public void OpenOptions() => _inner.OpenOptions();

    public void Report(string summary) => _inner.Report(summary);

    public FastRestore.Core.AboutInfo About() => _inner.About();
}
