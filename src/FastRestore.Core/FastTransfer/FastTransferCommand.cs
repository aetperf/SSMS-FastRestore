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

    /// <summary>Rows from which the load runs in parallel (method Physical).</summary>
    public long? ExpectedRows { get; set; }

    public int Degree { get; set; } = -2;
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
            "--targetserver", request.TargetServer,
            "--targettrusted",
            "--targetdatabase", request.TargetDatabase,
            "--targetschema", request.TargetSchema,
            "--targettable", request.TargetTable,
            "--loadmode", "Truncate",
            "--mapmethod", "Name",
            "--method", parallel ? "Physical" : "None",
        };
        if (parallel) arguments.AddRange(new[] { "--degree", request.Degree.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        arguments.AddRange(new[]
        {
            "--runid", RunId(request),
            "--license", request.LicensePath,
            "--nobanner",
        });
        return arguments;
    }

    public static string RunId(FastTransferRequest request) =>
        $"FastRestore_{request.TargetDatabase}_{request.SourceSchema}.{request.SourceTable}_{request.Point.FinishDate:yyyyMMddTHHmmss}";
}
