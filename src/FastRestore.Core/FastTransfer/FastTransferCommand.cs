using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FastRestore.Core.Backups;

namespace FastRestore.Core.FastTransfer;

/// <summary>One table restored from a backup point into a SQL Server table, with Windows authentication.</summary>
public sealed class FastTransferRequest
{
    public RestorePoint Point { get; set; } = null!;

    public string SourceSchema { get; set; } = string.Empty;

    public string SourceTable { get; set; } = string.Empty;

    public string TargetServer { get; set; } = string.Empty;

    public string TargetDatabase { get; set; } = string.Empty;

    public string TargetSchema { get; set; } = string.Empty;

    public string TargetTable { get; set; } = string.Empty;

    public string LicensePath { get; set; } = string.Empty;

    /// <summary>FastTransfer's --runid: FR- and 8 hex digits, new for each request; it also names the log file.</summary>
    public string RunId { get; set; } = FastTransferCommand.NewRunId();

    /// <summary>The rows of the table: without <see cref="Degree"/>, from <see cref="FastTransferCommand.ParallelThreshold"/> rows the load runs in parallel (method Physical, degree -2).</summary>
    public long? ExpectedRows { get; set; }

    /// <summary>
    /// <c>--degree</c> chosen for the table (<see cref="ParallelDegree"/>): 1 runs one stream (method None); another value
    /// runs in parallel (method Physical). Null: from <see cref="ExpectedRows"/>.
    /// </summary>
    public int? Degree { get; set; }

    /// <summary>Rows per INSERT BULK sub-batch of the target driver; null (or the default) keeps the driver's 1,000,000.</summary>
    public int? BulkBatchSize { get; set; }

    /// <summary>
    /// The driver took <c>restore_log=false</c> when the engine read the backup (<c>SchemaResult.LogKeptOut</c>): the source
    /// goes in <c>--sourceconnectstring</c> with <c>adbc.arpemsbackup.restore_log=false</c> (FastTransfer has no other way to
    /// give the driver this option), so the log backups the files may hold are never applied to the table.
    /// </summary>
    public bool KeepLogOut { get; set; }
}

public static class FastTransferCommand
{
    public const long ParallelThreshold = 1_000_000;

    /// <summary>
    /// The FastTransfer arguments: <c>backup_mssql</c> source naming exactly the files of the point, <c>adbc_mssql</c>
    /// target, <c>Truncate</c> (the target is a table FastRestore has just created), mapping by name.
    /// </summary>
    public static IReadOnlyList<string> Arguments(FastTransferRequest request)
    {
        RestorePoint point = request.Point ?? throw new ArgumentException("No restore point.", nameof(request));
        bool log = point.Kind == RestorePointKind.Log;
        if (!point.IsRestorable || (point.Directory is null && !log)) throw new ArgumentException("The restore point is not restorable: " + point.Describe(), nameof(request));

        string[] files = point.Files.Select(Path.GetFileName).ToArray()!;
        if (files.Any(f => string.IsNullOrEmpty(f)) || point.Files.Any(f => f.IndexOf(';') >= 0))
            throw new ArgumentException("A backup file name contains ';', which FastTransfer uses as a separator.", nameof(request));

        int degree = request.Degree ?? (request.ExpectedRows is long rows && rows >= ParallelThreshold ? -2 : 1);
        bool parallel = degree != 1;
        var arguments = new List<string> { "--sourceconnectiontype", "backup_mssql" };

        // FastTransfer refuses --sourceserver with --sourceconnectstring: the connection string then names the directory and
        // the files for the driver, and --sourcedatabase stays for FastTransfer's log.
        // Log backups applied: the files by their full paths (they are seldom in the directory of the full backup), and
        // --sourcedatabase names the full or differential backup they are applied to.
        if (log) arguments.AddRange(new[] { "--sourceconnectstring", LogConnectString(point.Files) });
        else if (request.KeepLogOut) arguments.AddRange(new[] { "--sourceconnectstring", SourceConnectString(point.Directory!, string.Join(";", files)) });
        else arguments.AddRange(new[] { "--sourceserver", point.Directory! });
        arguments.AddRange(new[]
        {
            "--sourcedatabase", log ? string.Join(";", (point.Base?.Files ?? point.Files).Select(Path.GetFileName)) : string.Join(";", files),
            "--sourceschema", request.SourceSchema,
            "--sourcetable", request.SourceTable,
            "--targetconnectiontype", "adbc_mssql",
        });

        // The driver sizes its sub-batches (--batchsize has no effect on an adbc_* target): another size goes in the
        // target connection string, which then also carries the server, database and Windows logon.
        if (request.BulkBatchSize is int batch && batch != BulkBatch.Default)
        {
            // --targetdatabase as well: not needed for the load (the connection string names the database), but it puts
            // the database in the context of FastTransfer's log lines and its "Target Database" line.
            arguments.AddRange(new[]
            {
                "--targetconnectstring", AdbcMssqlTarget.ConnectString(request.TargetServer, request.TargetDatabase, batch),
                "--targetdatabase", request.TargetDatabase,
            });
        }
        else
        {
            arguments.AddRange(new[] { "--targetserver", request.TargetServer, "--targettrusted", "--targetdatabase", request.TargetDatabase });
        }

        arguments.AddRange(new[]
        {
            "--targetschema", request.TargetSchema,
            "--targettable", request.TargetTable,
            "--loadmode", "Truncate",
            "--mapmethod", "Name",
            "--method", parallel ? "Physical" : "None",
        });
        if (parallel) arguments.AddRange(new[] { "--degree", ParallelDegree.Format(degree) });
        arguments.AddRange(new[]
        {
            "--runid", request.RunId,
            "--license", request.LicensePath,
            "--nobanner",
        });
        return arguments;
    }

    public const string RestoreLogOption = "adbc.arpemsbackup.restore_log";

    /// <summary>
    /// <c>--sourceconnectstring</c> of a <c>backup_mssql</c> source, as FastTransfer builds it from <c>--sourceserver</c> and
    /// <c>--sourcedatabase</c> (its BackupSource), with the log kept out of the state of the table.
    /// </summary>
    public static string SourceConnectString(string directory, string files) =>
        "adbc.arpemsbackup.path=" + AdbcMssqlTarget.Quote(directory) +
        ";adbc.arpemsbackup.file=" + AdbcMssqlTarget.Quote(files) +
        ";" + RestoreLogOption + "=false";

    /// <summary>
    /// <c>--sourceconnectstring</c> of a log point: the full backup, its differential and the log backups to apply, by
    /// their full paths, and <c>restore_log=true</c>: the state of the table at the end of the last log backup.
    /// </summary>
    public static string LogConnectString(IEnumerable<string> paths) =>
        "adbc.arpemsbackup.path=" + AdbcMssqlTarget.Quote(string.Join(";", paths)) + ";" + RestoreLogOption + "=true";

    /// <summary>A run id: <c>FR-</c> and the first 8 hex digits of a new GUID.</summary>
    public static string NewRunId() => "FR-" + Guid.NewGuid().ToString("N").Substring(0, 8);

    /// <summary>The log file of one table restore, named after its run id.</summary>
    public static string LogFileName(string targetDatabase, string sourceSchema, string sourceTable, string runId) =>
        $"FastRestore_{targetDatabase}_{sourceSchema}.{sourceTable}_{runId}.log";

    public static string LogFileName(FastTransferRequest request) =>
        LogFileName(request.TargetDatabase, request.SourceSchema, request.SourceTable, request.RunId);
}
