using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FastRestore.Core;
using FastRestore.Core.Backups;
using FastRestore.Core.Engine;
using FastRestore.Core.FastTransfer;
using FastRestore.Core.Restore;
using FastRestore.Core.Sql;
using FastRestore.UI;
using Microsoft.VisualStudio.Shell;
using Task = System.Threading.Tasks.Task;

namespace FastRestore.Vsix;

/// <summary>The wizard's access to SSMS, msdb, the backup files, FastRestore.Engine and FastTransfer.</summary>
internal sealed class RestoreBackend : IRestoreBackend
{
    private readonly ObjectExplorerNode _node;
    private readonly NodeConnection? _connection;
    private readonly Package _package;
    private readonly OutputLog _log;
    private readonly string _engine;
    private readonly string _ssmsVersion;
    private readonly bool _allowUnsigned;
    private readonly BackupIndexing _indexing;

    public RestoreBackend(ObjectExplorerNode node, NodeConnection? connection, OptionsPage options, Package package, OutputLog log, string ssmsVersion)
    {
        _node = node;
        _connection = connection;
        _package = package;
        _log = log;
        _ssmsVersion = ssmsVersion;
        _allowUnsigned = options.AllowUnsignedFastTransfer;
        _indexing = options.IndexRead;
        FileBrowser = options.FileBrowser;
        _engine = Path.Combine(Path.GetDirectoryName(typeof(RestoreBackend).Assembly.Location)!, "Engine", "FastRestore.Engine.exe");
        Source = new RestoreTarget(connection?.ServerName ?? node.Server ?? string.Empty, node.Database ?? string.Empty);
        LogDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FastRestore", "logs");

        // A release is one FastTransfer.exe with the drivers inside: the backup driver is taken out into %LOCALAPPDATA%.
        string driverCache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FastRestore", "drivers");
        FastTransfer = FastTransferInstallation.Inspect(options.ResolveFastTransferPath(), NullIfEmpty(options.LicensePath), File.Exists, FileVersion,
            (exe, file) => SingleFileBundle.Extract(exe, file, driverCache));
        SetupProblem = FindSetupProblem(options);
    }

    public string? SetupProblem { get; }

    public FastTransferInstallation? FastTransfer { get; }

    /// <summary>The node's instance and database; for backup files picked, the database of the backups once it is chosen.</summary>
    public RestoreTarget Source { get; private set; }

    public BackupFileBrowser FileBrowser { get; }

    public void UseSourceDatabase(string database) => Source = new RestoreTarget(Source.Server, database);

    public BackupFileState FileState(string path) => FileStateOf(path);

    public async Task<SetsResult> ListBackupSetsAsync(IReadOnlyList<string> files, IProgress<IndexProgress>? progress, CancellationToken cancellationToken)
    {
        string driver = FastTransfer!.DriverPath!;
        var arguments = new List<string> { "sets", "--driver", driver, "--license", FastTransfer.LicensePath!, "--paths", string.Join(";", files) };
        _log.Write($"Listing the backup sets of {string.Join(", ", files)} with {driver}.");
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        int code = await RunProcessAsync(_engine, arguments, line => stdout.AppendLine(line), line => EngineError(line, stderr, progress), cancellationToken).ConfigureAwait(false);
        SetsResult result;
        try
        {
            result = SetsResult.FromJson(stdout.ToString().Trim());
        }
        catch (Exception)
        {
            result = new SetsResult { Ok = false, Error = $"FastRestore.Engine failed (exit code {code}). {stderr.ToString().Trim()}" };
        }

        if (!result.Ok)
        {
            if (result.NeedsNewerDriver)
                result.Error += $" Driver used: {driver}, bundled with {FastTransfer.Executable}." +
                                " Restoring from backup files picked needs a FastTransfer that bundles ArpeMSBackup 0.7.0 or later: update FastTransfer, or set FastTransfer.exe in the FastRestore options to a newer one.";
            _log.Write($"Engine ({code}): {result.Error}");
        }
        else
        {
            _log.Write($"{result.Sets?.Length ?? 0} row(s) of backup sets.");
        }

        return result;
    }

    public async Task<IReadOnlyList<string>> ServerDrivesAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await Connection.QueryAsync(ServerFileEntry.DrivesQuery, new Dictionary<string, object?>(), r => r.GetString(0), "master", cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // before SQL Server 2017, or VIEW SERVER STATE refused: xp_fixeddrives (drive letter, MB free)
            return await Connection.QueryAsync(ServerFileEntry.DrivesQueryFallback, new Dictionary<string, object?>(), r => r.GetString(0) + @":\", "master", cancellationToken)
                .ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<ServerFileEntry>> ServerDirectoryAsync(string path, CancellationToken cancellationToken)
    {
        var parameters = new Dictionary<string, object?> { ["@path"] = path };
        try
        {
            return await Connection.QueryAsync(ServerFileEntry.ListQuery, parameters,
                r => new ServerFileEntry(r.GetString(0), r.GetBoolean(1), r.IsDBNull(2) ? null : Convert.ToInt64(r.GetValue(2))), "master", cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // xp_dirtree path, depth 1, files too: subdirectory, depth, file (1 for a file)
            var entries = await Connection.QueryAsync(ServerFileEntry.ListQueryFallback, parameters,
                r => new ServerFileEntry(r.GetString(0), Convert.ToInt32(r.GetValue(2)) == 0), "master", cancellationToken).ConfigureAwait(false);
            return entries.OrderBy(e => e.IsDirectory ? 0 : 1).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    /// <summary>The source database of the Object Explorer node: the live table is read there.</summary>
    private string SourceDatabase => Source.Database;

    /// <summary>
    /// A connection to the target: the node's own when the instance is the same, otherwise the same connection settings
    /// on the other instance with Windows authentication (the only one FastRestore supports for now).
    /// </summary>
    private NodeConnection ConnectionTo(string server) => Source.SameServer(server) ? Connection : Connection.OnServer(server);

    public string LogDirectory { get; }

    /// <summary>On a line of its own under the time, so that the table of the summary stays aligned.</summary>
    public void Report(string summary) => _log.Write("Restore summary:" + Environment.NewLine + summary.TrimEnd());

    private NodeConnection Connection => _connection ?? throw new InvalidOperationException("No connection.");

    public AboutInfo About()
    {
        System.Reflection.Assembly assembly = typeof(RestoreBackend).Assembly;
        string directory = Path.GetDirectoryName(assembly.Location)!;
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var info = new AboutInfo
        {
            ExtensionVersion = AboutInfo.WithoutBuild(
                (Attribute.GetCustomAttribute(assembly, typeof(System.Reflection.AssemblyInformationalVersionAttribute)) as System.Reflection.AssemblyInformationalVersionAttribute)?.InformationalVersion
                ?? assembly.GetName().Version?.ToString() ?? "?"),
            PackageVersion = AboutInfo.ManifestVersion(ReadOrNull(Path.Combine(directory, "extension.vsixmanifest"))),
#if SSMS20
            Build = "SSMS 20",
#else
            Build = "SSMS 21/22",
#endif
            SsmsVersion = _ssmsVersion,
            Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription + (Environment.Is64BitProcess ? ", 64-bit" : ", 32-bit"),
            Windows = $"{System.Runtime.InteropServices.RuntimeInformation.OSDescription.Trim()} ({System.Runtime.InteropServices.RuntimeInformation.OSArchitecture})",
            FastTransferPath = string.IsNullOrEmpty(FastTransfer?.Executable) ? null : FastTransfer!.Executable,
            UnsignedAllowed = _allowUnsigned,
            Indexing = _indexing == BackupIndexing.FullRead ? "FullRead (every page header read)" : "FastIndex (the page headers that name the extents)",
            Problem = FastTransfer?.Problem,
            PrivateFolders = new[]
            {
                new KeyValuePair<string, string>(local, "%LOCALAPPDATA%"),
                new KeyValuePair<string, string>(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "%APPDATA%"),
                new KeyValuePair<string, string>(Path.GetTempPath(), "%TEMP%"),
                new KeyValuePair<string, string>(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "%USERPROFILE%"),
            },
            UserName = Environment.UserName,
        };

        if (info.FastTransferPath is string exe && File.Exists(exe))
        {
            info.FastTransferFound = true;
            info.FastTransferVersion = FastTransfer!.Version ?? FileVersion(exe);
            info.SignatureValid = Authenticode.IsValid(exe);
            info.Signer = info.SignatureValid == true ? Authenticode.Subject(exe) : null;
            info.LicensePath = FastTransfer.LicensePath;
            info.DriverPath = FastTransfer.DriverPath;
            info.DriverHash = FastTransfer.DriverPath is string driver ? ShortHash(driver) : null;
        }

        return info;
    }

    private static string? ReadOrNull(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The first 12 hex digits of a file's SHA-256: the driver's DLL has no version resource.</summary>
    private static string? ShortHash(string path)
    {
        try
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            using FileStream file = File.OpenRead(path);
            return string.Concat(sha.ComputeHash(file).Take(6).Select(b => b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private string? FindSetupProblem(OptionsPage options)
    {
        if (_node.Kind is not (NodeKind.Table or NodeKind.Database or NodeKind.Databases)) return "Right-click a table, a database or the Databases folder.";

        if (_connection is null) return "The connection of this Object Explorer node cannot be read.";

        if (!_connection.IntegratedSecurity)
            return $"This server is connected with {_connection.Describe()}. FastRestore runs FastTransfer with Windows authentication only for now: " +
                   "a SQL login password cannot be passed to FastTransfer safely yet (aetperf/FastTransfert#132). Connect with Windows authentication.";

        if (FastTransfer is null || !FastTransfer.IsUsable) return FastTransfer?.Problem ?? "FastTransfer not found.";

        bool signed = Authenticode.IsValid(FastTransfer.Executable);
        string? trust = FastTransferTrust.Check(signed, signed ? Authenticode.Subject(FastTransfer.Executable) : null, options.AllowUnsignedFastTransfer);
        if (trust is not null) return trust;
        if (!signed) _log.Write($"Warning: {FastTransfer.Executable} is not signed; allowed by the FastRestore options.");

        if (!File.Exists(_engine)) return $"FastRestore.Engine.exe not found ({_engine}): reinstall FastRestore.";
        return null;
    }

    public async Task<string?> GetRemoteWarningAsync(CancellationToken cancellationToken)
    {
        if (_connection is null) return null;
        object? host = await _connection.ExecuteScalarAsync("SELECT CAST(SERVERPROPERTY('ComputerNamePhysicalNetBIOS') AS nvarchar(128))", null, cancellationToken).ConfigureAwait(false);
        string? sqlHost = host as string;
        if (MachineNames.IsSameMachine(sqlHost, Environment.MachineName)) return null;
        return $"FastRestore reads the backup files from this machine ({Environment.MachineName}), at the paths recorded by the server {sqlHost ?? _node.Server}. " +
               "Backups on the server's local disks will not be found and their days will not show as restorable. For normal use, run SSMS on the SQL Server machine.";
    }

    public async Task<IReadOnlyList<RestorePoint>> LoadRestorePointsAsync(bool withLogs, CancellationToken cancellationToken)
    {
        var parameters = new Dictionary<string, object?> { ["@database"] = _node.Database };
        List<BackupSetRecord> sets = await Connection.QueryAsync(withLogs ? BackupHistoryQuery.SetsWithLogs : BackupHistoryQuery.Sets, parameters, BackupHistoryReader.ReadSet, "msdb", cancellationToken).ConfigureAwait(false);
        List<MediaFamilyRecord> families = await Connection.QueryAsync(withLogs ? BackupHistoryQuery.FamiliesWithLogs : BackupHistoryQuery.Families, parameters, BackupHistoryReader.ReadFamily, "msdb", cancellationToken).ConfigureAwait(false);
        var current = (await Connection.QueryAsync(BackupHistoryQuery.CurrentDatabase, parameters, BackupHistoryReader.ReadCurrentDatabase, "master", cancellationToken).ConfigureAwait(false))
            .FirstOrDefault();

        // File checks can be slow on a share: off the UI thread.
        IReadOnlyList<RestorePoint> points = await Task.Run(() =>
            RestorePointPlanner.Plan(sets, families, FileStateOf, _node.Database!, current.Guid, current.Tde, withLogs), cancellationToken).ConfigureAwait(false);
        _log.Write($"{_node.Database}: {sets.Count} backup set(s) in msdb, {points.Count(p => p.IsRestorable)} restorable point(s).");
        return points;
    }

    private static BackupFileState FileStateOf(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists ? new BackupFileState(true, file.LastWriteTime, file.Length) : BackupFileState.Missing;
        }
        catch (Exception)
        {
            return BackupFileState.Missing;
        }
    }

    public async Task<bool> ObjectExistsAsync(RestoreTarget target, string schema, string name, CancellationToken cancellationToken)
    {
        var parameters = new Dictionary<string, object?> { ["@schema"] = schema, ["@name"] = name };
        object? count = await ConnectionTo(target.Server).ExecuteScalarAsync(TableDdl.ObjectExists, target.Database, cancellationToken, parameters).ConfigureAwait(false);
        return Convert.ToInt32(count) > 0;
    }

    public async Task<long?> LiveRowCountAsync(string schema, string table, CancellationToken cancellationToken)
    {
        const string sql = "SELECT SUM(p.rows) FROM sys.partitions AS p WHERE p.object_id = OBJECT_ID(@name) AND p.index_id IN (0, 1);";
        var parameters = new Dictionary<string, object?> { ["@name"] = SqlIdentifier.Quote(schema, table) };
        object? rows = await Connection.ExecuteScalarAsync(sql, SourceDatabase, cancellationToken, parameters).ConfigureAwait(false);
        return rows is null ? null : Convert.ToInt64(rows);
    }

    public async Task<IReadOnlyList<LiveColumn>> LiveColumnsAsync(string schema, string table, CancellationToken cancellationToken)
    {
        var parameters = new Dictionary<string, object?> { ["@name"] = SqlIdentifier.Quote(schema, table) };
        return await Connection.QueryAsync(ComputedColumns.LiveColumnsQuery, parameters,
            r => new LiveColumn(r.GetString(0), r.GetBoolean(1), r.GetBoolean(2), r.IsDBNull(3) ? null : r.GetString(3)),
            SourceDatabase, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The tables are read as FastTransfer will load them: without the log backups the files may hold.</summary>
    private void AddKeepLogOut(List<string> engineArguments, RestorePoint point)
    {
        if (point.Kind == RestorePointKind.Log) engineArguments.AddRange(new[] { "--restore-log", "true" });
        else if (FastTransfer!.KeepsLogOut) engineArguments.AddRange(new[] { "--restore-log", "false" });
    }

    /// <summary>
    /// The files of a point for the engine: a directory and names, or full paths for a log point (its log backups are
    /// seldom in the directory of the full backup).
    /// </summary>
    private static IEnumerable<string> FilesOf(RestorePoint point) => point.Kind == RestorePointKind.Log
        ? new[] { "--paths", string.Join(";", point.Files) }
        : new[] { "--dir", point.Directory!, "--files", string.Join(";", point.Files.Select(Path.GetFileName)) };

    public async Task<SchemaResult> ReadBackupSchemaAsync(RestorePoint point, string schema, string table, IProgress<IndexProgress>? progress, CancellationToken cancellationToken)
    {
        var arguments = new List<string>
        {
            "schema",
            "--driver", FastTransfer!.DriverPath!,
            "--license", FastTransfer.LicensePath!,
        };
        arguments.AddRange(FilesOf(point));
        arguments.AddRange(new[] { "--schema", schema, "--table", table });
        AddKeepLogOut(arguments, point);
        _log.Write($"Reading {schema}.{table} from {string.Join(", ", point.Files)}.");
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        int code = await RunProcessAsync(_engine, arguments, line => stdout.AppendLine(line), line => EngineError(line, stderr, progress), cancellationToken).ConfigureAwait(false);
        try
        {
            SchemaResult result = SchemaResult.FromJson(stdout.ToString().Trim());
            if (!result.Ok) _log.Write($"Engine ({code}): {result.Error}");
            return result;
        }
        catch (Exception)
        {
            string error = $"FastRestore.Engine failed (exit code {code}). {stderr.ToString().Trim()}";
            _log.Write(error);
            return new SchemaResult { Ok = false, Error = error };
        }
    }

    public async Task<TablesResult> ListBackupTablesAsync(RestorePoint point, IProgress<IndexProgress>? progress, CancellationToken cancellationToken)
    {
        string driver = FastTransfer!.DriverPath!;
        var arguments = new List<string>
        {
            "tables",
            "--driver", driver,
            "--license", FastTransfer!.LicensePath!,
        };
        arguments.AddRange(FilesOf(point));
        AddKeepLogOut(arguments, point);
        _log.Write($"Listing the tables of {string.Join(", ", point.Files)} with {driver}.");
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        int code = await RunProcessAsync(_engine, arguments, line => stdout.AppendLine(line), line => EngineError(line, stderr, progress), cancellationToken).ConfigureAwait(false);
        TablesResult result;
        try
        {
            result = TablesResult.FromJson(stdout.ToString().Trim());
        }
        catch (Exception)
        {
            result = new TablesResult { Ok = false, Error = $"FastRestore.Engine failed (exit code {code}). {stderr.ToString().Trim()}" };
        }

        if (!result.Ok)
        {
            // A driver older than 0.4.0 has no catalog: the FastTransfer installed is too old.
            if (result.NeedsNewerDriver)
                result.Error += $" Driver used: {driver}, bundled with {FastTransfer.Executable}." +
                                " FastRestore needs a FastTransfer that bundles ArpeMSBackup 0.4.0 or later: update FastTransfer, or set FastTransfer.exe in the FastRestore options to a newer one.";
            _log.Write($"Engine ({code}): {result.Error}");
        }
        else
        {
            _log.Write($"{result.Tables?.Length ?? 0} table(s) in the backup (version {result.BackupFinishDate}).");
        }

        return result;
    }

    public async Task<IReadOnlyList<DatabaseFileRecord>> BackupFilesAsync(BackupSetRecord set, CancellationToken cancellationToken)
    {
        var parameters = new Dictionary<string, object?> { ["@set"] = set.SetId };
        return await Connection.QueryAsync(BackupHistoryQuery.Files, parameters, BackupHistoryReader.ReadFile, "msdb", cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ExistingObject>> ExistingObjectsAsync(RestoreTarget target, CancellationToken cancellationToken) =>
        await ConnectionTo(target.Server).QueryAsync(RestoreTargets.ExistingObjectsQuery, new Dictionary<string, object?>(),
            r => new ExistingObject(r.GetString(0), r.GetString(1), Convert.ToInt32(r.GetValue(2)) == 1), target.Database, cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<string>> ListDatabasesAsync(string server, CancellationToken cancellationToken) =>
        await ConnectionTo(server).QueryAsync(RestoreTarget.DatabasesQuery, new Dictionary<string, object?>(), r => r.GetString(0), "master", cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<string>> ListFilegroupsAsync(RestoreTarget target, CancellationToken cancellationToken) =>
        await ConnectionTo(target.Server).QueryAsync(TableStorage.FilegroupsQuery, new Dictionary<string, object?>(), r => r.GetString(0), target.Database, cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<string>> ListSchemasAsync(RestoreTarget target, CancellationToken cancellationToken) =>
        await ConnectionTo(target.Server).QueryAsync(RestoreTarget.SchemasQuery, new Dictionary<string, object?>(), r => r.GetString(0), target.Database, cancellationToken).ConfigureAwait(false);

    /// <summary>A line of the engine's stderr: its indexing progress, or an error kept for the message.</summary>
    private static void EngineError(string line, StringBuilder stderr, IProgress<IndexProgress>? progress)
    {
        IndexProgress? indexing = IndexProgress.TryParse(line);
        if (indexing is not null) progress?.Report(indexing);
        else lock (stderr) stderr.AppendLine(line);
    }

    public Task ExecuteSqlAsync(RestoreTarget target, string sql, CancellationToken cancellationToken) => ConnectionTo(target.Server).ExecuteAsync(sql, target.Database, cancellationToken);

    public async Task<int> RunFastTransferAsync(IReadOnlyList<string> arguments, string logFile, Action<string> output, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(logFile)!);

        // Short console lines (time, level, message): FastTransfer's default line hides the message in the run log.
        Directory.CreateDirectory(LogDirectory);
        string settings = Path.Combine(LogDirectory, FastTransferLogSettings.FileName);
        if (!File.Exists(settings) || File.ReadAllText(settings) != FastTransferLogSettings.Json) File.WriteAllText(settings, FastTransferLogSettings.Json, new UTF8Encoding(false));
        arguments = arguments.Concat(new[] { "--settingsfile", settings }).ToList();

        using var writer = new StreamWriter(logFile, append: false, new UTF8Encoding(false)) { AutoFlush = true };
        writer.WriteLine("# " + CommandLine.ToPowerShell(FastTransfer!.Executable, arguments).Replace("\n", "\n# "));
        object gate = new();
        void Line(string line)
        {
            lock (gate) writer.WriteLine(line);
            output(line);
        }

        _log.Write($"FastTransfer: {FastTransfer.Executable} (log {logFile}).");
        int code = await RunProcessAsync(FastTransfer.Executable, arguments, Line, Line, cancellationToken).ConfigureAwait(false);
        _log.Write($"FastTransfer exit code {code}.");
        return code;
    }

    /// <summary>Runs a process from FastRestore's own directory, never the user's current directory.</summary>
    private async Task<int> RunProcessAsync(string executable, IReadOnlyList<string> arguments, Action<string> stdout, Action<string> stderr, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(LogDirectory);
        var start = new ProcessStartInfo(executable, CommandLine.Join(arguments))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = LogDirectory,
        };

        // How the backup driver indexes a compressed backup, the same in the engine and in FastTransfer (one index file).
        KeyValuePair<string, string?> indexing = BackupIndexingEnvironment.For(_indexing);
        if (indexing.Value is null) start.EnvironmentVariables.Remove(indexing.Key);
        else start.EnvironmentVariables[indexing.Key] = indexing.Value;

        using var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var outputDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var errorDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        process.OutputDataReceived += (_, e) => { if (e.Data is null) outputDone.TrySetResult(true); else stdout(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is null) errorDone.TrySetResult(true); else stderr(e.Data); };
        process.Exited += (_, _) => exited.TrySetResult(0);

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using (cancellationToken.Register(() => Kill(process)))
        {
            await exited.Task.ConfigureAwait(false);
            await Task.WhenAll(outputDone.Task, errorDone.Task).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return process.ExitCode;
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill();
        }
        catch (Exception)
        {
            // Already gone.
        }
    }

    public void OpenOptions()
    {
        ThreadHelper.JoinableTaskFactory.Run(async () =>
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
#if SSMS20
            _package.ShowOptionPage(typeof(OptionsPage));
#else
            // SSMS 22: its own options, at the FastRestore category (the classic page is hidden there).
            if (!UnifiedSettings.Show(_package, "fastRestore.general", _log)) _package.ShowOptionPage(typeof(OptionsPage));
#endif
        });
    }

    private static Version? FileVersion(string path)
    {
        try
        {
            FileVersionInfo info = FileVersionInfo.GetVersionInfo(path);
            return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value!.Trim().Trim('"');
}
