using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Apache.Arrow;
using Apache.Arrow.Adbc;
using Apache.Arrow.Adbc.C;
using Apache.Arrow.Ipc;
using FastRestore.Core.Engine;

namespace FastRestore.Engine;

/// <summary>
/// <c>FastRestore.Engine.exe schema --driver &lt;dll&gt; --license &lt;lic&gt; --dir &lt;directory&gt; --files &lt;a.bak;b.bak&gt; --schema &lt;s&gt; --table &lt;t&gt;</c>
/// writes a <see cref="SchemaResult"/> as JSON on stdout. Exit code 0 when the table was read, 1 when the driver
/// refused (the error is in the JSON), 2 on bad arguments.
/// </summary>
internal static class Program
{
    private const string TypeKey = "ARPEMSBACKUP:type";
    private const string FinishDateKey = "ARPEMSBACKUP:backup_finish_date";
    private const string ChainKey = "ARPEMSBACKUP:backup_chain";

    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        SchemaResult result;
        int code;
        try
        {
            Dictionary<string, string> options = Parse(args, out string command);
            if (command != "schema") throw new ArgumentException("Usage: FastRestore.Engine.exe schema --driver <dll> --license <lic> --dir <directory> --files <a.bak;b.bak> --schema <schema> --table <table>");
            result = ReadSchema(Required(options, "driver"), Required(options, "license"), Required(options, "dir"), Required(options, "files"), Required(options, "schema"), Required(options, "table"));
            code = result.Ok ? 0 : 1;
        }
        catch (ArgumentException ex)
        {
            result = new SchemaResult { Ok = false, Error = ex.Message };
            code = 2;
        }
        catch (Exception ex)
        {
            result = new SchemaResult { Ok = false, Error = Describe(ex) };
            code = 1;
        }

        Console.Out.Write(result.ToJson());
        Console.Out.Flush();
        return code;
    }

    private static SchemaResult ReadSchema(string driverPath, string license, string directory, string files, string schemaName, string table)
    {
        if (!File.Exists(driverPath)) throw new ArgumentException($"Driver not found: {driverPath}");

        // The driver's own directory first for anything it loads next to it.
        SetDllDirectory(Path.GetDirectoryName(Path.GetFullPath(driverPath)));

        using AdbcDriver driver = CAdbcDriverImporter.Load(Path.GetFullPath(driverPath));
        var databaseOptions = new Dictionary<string, string>
        {
            ["adbc.arpemsbackup.path"] = directory,
            ["adbc.arpemsbackup.file"] = files,
            ["arpeio.adbc.license_file"] = license,
        };
        using AdbcDatabase database = driver.Open(databaseOptions);
        using AdbcConnection connection = database.Connect(new Dictionary<string, string>());

        Schema schema = connection.GetTableSchema(null, schemaName, table);
        string? finishDate = Metadata(schema.Metadata, FinishDateKey);
        string? chain = Metadata(schema.Metadata, ChainKey);

        // The version read is in the metadata of a query's schema; GetTableSchema may not carry it.
        if (finishDate is null)
        {
            using AdbcStatement statement = connection.CreateStatement();
            statement.SqlQuery = $"SELECT TOP 0 * FROM [{schemaName.Replace("]", "]]")}].[{table.Replace("]", "]]")}]";
            QueryResult query = statement.ExecuteQuery();
            using IArrowArrayStream? stream = query.Stream;
            if (stream is not null)
            {
                finishDate = Metadata(stream.Schema.Metadata, FinishDateKey);
                chain ??= Metadata(stream.Schema.Metadata, ChainKey);
            }
        }

        var columns = schema.FieldsList.Select(f => new SchemaColumn
        {
            Name = f.Name,
            Type = Metadata(f.Metadata, TypeKey) ?? string.Empty,
            Nullable = f.IsNullable,
        }).ToArray();

        return new SchemaResult { Ok = true, Columns = columns, BackupFinishDate = finishDate, BackupChain = chain };
    }

    private static string? Metadata(IReadOnlyDictionary<string, string>? metadata, string key) =>
        metadata is not null && metadata.TryGetValue(key, out string? value) && !string.IsNullOrEmpty(value) ? value : null;

    private static Dictionary<string, string> Parse(string[] args, out string command)
    {
        if (args.Length == 0) throw new ArgumentException("No command.");
        command = args[0];
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length) throw new ArgumentException($"Unexpected argument: {args[i]}");
            options[args[i].Substring(2)] = args[++i];
        }

        return options;
    }

    private static string Required(Dictionary<string, string> options, string name) =>
        options.TryGetValue(name, out string? value) && !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException($"--{name} is required.");

    private static string Describe(Exception ex)
    {
        var parts = new List<string>();
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            if (!parts.Contains(e.Message)) parts.Add(e.Message);
        }

        return string.Join(" ", parts);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string? path);
}
