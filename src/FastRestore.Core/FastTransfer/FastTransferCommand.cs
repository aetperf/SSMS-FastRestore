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

    /// <summary>Rows from which the load runs in parallel (method Physical).</summary>
    public long? ExpectedRows { get; set; }

    public int Degree { get; set; } = -2;

    /// <summary>Rows per INSERT BULK sub-batch of the target driver; null (or the default) keeps the driver's 1,000,000.</summary>
    public int? BulkBatchSize { get; set; }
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
        if (!point.IsRestorable || point.Directory is null) throw new ArgumentException("The restore point is not restorable: " + point.Describe(), nameof(request));

        string[] files = point.Files.Select(Path.GetFileName).ToArray()!;
        if (files.Any(f => string.IsNullOrEmpty(f) || f.IndexOf(';') >= 0))
            throw new ArgumentException("A backup file name contains ';', which FastTransfer uses as a separator.", nameof(request));

        bool parallel = request.ExpectedRows is long rows && rows >= ParallelThreshold;
        var arguments = new List<string>
        {
            "--sourceconnectiontype", "backup_mssql",
            "--sourceserver", point.Directory,
            "--sourcedatabase", string.Join(";", files),
            "--sourceschema", request.SourceSchema,
            "--sourcetable", request.SourceTable,
            "--targetconnectiontype", "adbc_mssql",
        };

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
        if (parallel) arguments.AddRange(new[] { "--degree", request.Degree.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        arguments.AddRange(new[]
        {
            "--runid", request.RunId,
            "--license", request.LicensePath,
            "--nobanner",
        });
        return arguments;
    }

    /// <summary>A run id: <c>FR-</c> and the first 8 hex digits of a new GUID.</summary>
    public static string NewRunId() => "FR-" + Guid.NewGuid().ToString("N").Substring(0, 8);

    /// <summary>The log file of one table restore, named after its run id.</summary>
    public static string LogFileName(string targetDatabase, string sourceSchema, string sourceTable, string runId) =>
        $"FastRestore_{targetDatabase}_{sourceSchema}.{sourceTable}_{runId}.log";

    public static string LogFileName(FastTransferRequest request) =>
        LogFileName(request.TargetDatabase, request.SourceSchema, request.SourceTable, request.RunId);
}
