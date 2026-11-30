using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Apache.Arrow;
using FastRestore.Core.Engine;

namespace FastRestore.Engine;

/// <summary>
/// Reads a SQL Server backup with the ArpeMSBackup ADBC driver, out of SSMS, and writes JSON on stdout:
/// <list type="bullet">
/// <item><c>schema --driver &lt;dll&gt; --license &lt;lic&gt; --dir &lt;directory&gt; --files &lt;a.bak;b.bak&gt; --schema &lt;s&gt; --table &lt;t&gt;</c>: a <see cref="SchemaResult"/>.</item>
/// <item><c>tables --driver ... --license ... --dir ... --files ... [--restore-point set:&lt;uuid&gt;]</c>: a <see cref="TablesResult"/> (driver 0.4.0+).</item>
/// <item><c>schema</c>, <c>tables</c>, <c>view</c>: <c>--restore-log false</c> keeps the log backups among the files out of the tables read (driver 0.8.0+), <c>true</c> applies them (driver 0.8.1+; refused by 0.8.0); <c>--paths</c> instead of <c>--dir</c> and <c>--files</c> gives the files by their full paths.</item>
/// <item><c>view ... --name &lt;sys.view&gt;</c>: the rows of a catalog view, one per line (diagnostics).</item>
/// <item><c>sets --driver ... --license ... --paths &lt;C:\a.bak;D:\b.diff&gt; [--index-dir &lt;dir&gt;]</c>: a <see cref="SetsResult"/>, the backup
/// sets of files the user picked (driver 0.7.0+).</item>
/// </list>
/// Exit code 0 on success, 1 when the driver refused (the error is in the JSON), 2 on bad arguments.
/// </summary>
internal static class Program
{
    private const string TypeKey = "ARPEMSBACKUP:type";
    private const string FinishDateKey = "ARPEMSBACKUP:backup_finish_date";
    private const string ChainKey = "ARPEMSBACKUP:backup_chain";
    private const string LogAppliedKey = "ARPEMSBACKUP:log_applied_lsn";
    private const string RestoreLogOption = "adbc.arpemsbackup.restore_log";

    private const string Usage =
        "Usage: FastRestore.Engine.exe schema|tables|view --driver <dll> --license <lic> --dir <directory> --files <a.bak;b.bak> " +
        "(or --paths <C:\\a.bak;D:\\b.trn>) [--restore-point <value>] [--restore-log false|true] [--schema <schema> --table <table>] [--name <view>]; " +
        "FastRestore.Engine.exe sets --driver <dll> --license <lic> --paths <C:\\a.bak;D:\\b.diff> [--index-dir <dir>]";

    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        string command = args.Length > 0 ? args[0] : string.Empty;
        try
        {
            Dictionary<string, string> options = Parse(args);
            if (command == "sets")
            {
                string setsDriver = Required(options, "driver");
                if (!System.IO.File.Exists(setsDriver)) throw new ArgumentException($"Driver not found: {setsDriver}");
                return Write(ListSets(setsDriver, Required(options, "license"), Required(options, "paths"),
                    options.TryGetValue("index-dir", out string? sx) ? sx : null).ToJson(), 0);
            }

            // --paths: the files by their full paths (a log point: full, differential and log backups, in several directories).
            string driver = Required(options, "driver"), license = Required(options, "license");
            string? paths = options.TryGetValue("paths", out string? ps) && !string.IsNullOrWhiteSpace(ps) ? ps : null;
            string dir = paths ?? Required(options, "dir");
            string? files = paths is null ? Required(options, "files") : null;
            string? point = options.TryGetValue("restore-point", out string? p) ? p : null;
            string? indexDir = options.TryGetValue("index-dir", out string? x) ? x : null;
            string? restoreLog = options.TryGetValue("restore-log", out string? l) ? l : null;
            if (!System.IO.File.Exists(driver)) throw new ArgumentException($"Driver not found: {driver}");

            try
            {
                return Read(command, options, driver, license, dir, files, point, indexDir, restoreLog);
            }
            catch (Exception ex) when (restoreLog == "false" && ex is not ArgumentException && IsUnknownOption(ex))
            {
                // A driver older than 0.8.0 refuses the option it does not know, and never applies the log: read without it.
                return Read(command, options, driver, license, dir, files, point, indexDir, null);
            }
            catch (Exception ex) when (restoreLog == "true" && ex is not ArgumentException && (IsUnknownOption(ex) || IsLogRefusal(ex)))
            {
                return Write(Failure(command, LogNotApplied + " Driver: " + Describe(ex), logNotApplied: true), 1);
            }
        }
        catch (ArgumentException ex)
        {
            return Write(Failure(command, ex.Message), 2);
        }
        catch (Exception ex)
        {
            return Write(Failure(command, Describe(ex)), 1);
        }
    }

    /// <param name="restoreLog"><c>false</c>: the driver is told to keep the log backups among the files out of the tables
    /// (0.8.0+); the result says so (<see cref="SchemaResult.LogKeptOut"/>), and FastTransfer is then told the same.</param>
    private const string LogNotApplied =
        "The ArpeMSBackup driver bundled with this FastTransfer does not apply log backups to a table (ArpeMSBackup 0.8.1, " +
        "FastTransfer 1.1.5, or later is needed): choose a full or differential backup, or untick \"Apply log backups\".";

    private static bool IsUnknownOption(Exception ex)
    {
        string text = Describe(ex);
        return text.IndexOf(RestoreLogOption, StringComparison.Ordinal) >= 0 && text.IndexOf("unknown", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    /// <summary>ArpeMSBackup 0.8.0: "restore_log=true: the log backups are not applied to the state of a table in this release".</summary>
    private static bool IsLogRefusal(Exception ex) => Describe(ex).IndexOf("restore_log=true", StringComparison.Ordinal) >= 0;

    private static int Read(string command, Dictionary<string, string> options, string driver, string license, string dir, string? files,
        string? point, string? indexDir, string? restoreLog)
    {
        // First open of a backup: index it with its progress on stderr ("progress {json}"); then the session opens at once.
        if (command is "schema" or "tables")
        {
            IndexWarmup.Run(System.IO.Path.GetFullPath(driver), BackupSession.Options(license, dir, files, point, indexDir, restoreLog), json =>
            {
                Console.Error.WriteLine(IndexProgress.ToLine(json));
                Console.Error.Flush();
            });
        }

        using var session = new BackupSession(driver, license, dir, files, point, indexDir, restoreLog);
        bool logKeptOut = string.Equals(restoreLog, "false", StringComparison.Ordinal);
        switch (command)
        {
            case "schema":
                SchemaResult schema = ReadSchema(session, Required(options, "schema"), Required(options, "table"), alwaysQuery: restoreLog == "true");
                schema.LogKeptOut = logKeptOut;
                return Write(schema.ToJson(), 0);
            case "tables":
                TablesResult tables = ReadTables(session);
                tables.LogKeptOut = logKeptOut;

                // Log backups applied: the driver says what it cannot do when rows are asked for, not on its catalog
                // (0.8.0 refuses restore_log=true there), and gives there the LSN the log is applied to (0.8.1). Ask
                // now, before the user picks tables.
                if (restoreLog == "true" && tables.Ok && tables.Tables?.FirstOrDefault(t => t.Error is null) is BackupTable first)
                {
                    Schema? probe = session.Query($"SELECT TOP 0 * FROM {Quote(first.Schema)}.{Quote(first.Name)}").Schema;
                    tables.LogAppliedLsn ??= Metadata(probe?.Metadata, LogAppliedKey);
                }
                return Write(tables.ToJson(), 0);
            case "view":
                foreach (var row in session.Query($"SELECT * FROM {Required(options, "name")}").Rows)
                    Console.Out.WriteLine(string.Join(" | ", row.Select(kv => $"{kv.Key}={kv.Value}")));
                return 0;
            default:
                throw new ArgumentException(Usage);
        }
    }

    private static string Failure(string command, string error, bool logNotApplied = false) => command switch
    {
        "tables" => new TablesResult { Ok = false, Error = error, LogNotApplied = logNotApplied }.ToJson(),
        "sets" => new SetsResult { Ok = false, Error = error }.ToJson(),
        _ => new SchemaResult { Ok = false, Error = error, LogNotApplied = logNotApplied }.ToJson(),
    };

    /// <summary>
    /// The backup sets of files the user picked (driver 0.7.0+, <c>adbc.arpemsbackup.open=sets</c>): the first read of files
    /// with no index yet reports its progress on stderr, as an open does, and saves their index for the restore that follows.
    /// </summary>
    private static SetsResult ListSets(string driver, string license, string paths, string? indexDir)
    {
        string[] files = paths.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
        Dictionary<string, string> options = BackupSession.SetsOptions(license, files, indexDir);
        IndexWarmup.Run(System.IO.Path.GetFullPath(driver), options, json =>
        {
            Console.Error.WriteLine(IndexProgress.ToLine(json));
            Console.Error.Flush();
        });
        try
        {
            using var session = new BackupSession(driver, options);
            var rows = session.Query("SELECT * FROM arpemsbackup.backup_sets").Rows;
            return new SetsResult { Ok = true, Sets = rows.Select(SetRow).ToArray() };
        }
        catch (Exception ex) when (Describe(ex).IndexOf("adbc.arpemsbackup.open", StringComparison.Ordinal) >= 0)
        {
            return new SetsResult
            {
                Ok = false,
                NeedsNewerDriver = true,
                Error = "This ArpeMSBackup driver cannot list the backup sets of files (" + Describe(ex) + "). ArpeMSBackup 0.7.0 or later is needed.",
            };
        }
    }

    private static BackupSetRow SetRow(Dictionary<string, object?> r)
    {
        string? Text(string name) => r.TryGetValue(name, out object? v) ? v as string : null;
        int? Number(string name) => r.TryGetValue(name, out object? v) && v is long n ? (int)n : null;
        bool Flag(string name) => r.TryGetValue(name, out object? v) && v is bool b && b;
        return new BackupSetRow
        {
            MediaSet = Number("media_set") ?? 0,
            MediaSetId = Text("media_set_id"),
            FamilyCount = Number("family_count"),
            Files = Text("files"),
            Position = Number("position"),
            Kind = Text("kind"),
            Usable = Flag("usable"),
            Complete = Flag("complete"),
            BackupSetGuid = Text("backup_set_guid"),
            DifferentialBaseGuid = Text("differential_base_guid"),
            FamilyGuid = Text("family_guid"),
            DatabaseName = Text("database_name"),
            ServerName = Text("server_name"),
            StartDate = Text("backup_start_date"),
            FinishDate = Text("backup_finish_date"),
            SoftwareVersion = Text("software_version"),
            AbsentFiles = Number("absent_files") ?? 0,
            Problem = Text("problem"),
            FirstLsn = Text("first_lsn"),
            LastLsn = Text("last_lsn"),
        };
    }

    private static int Write(string text, int code)
    {
        Console.Out.Write(text);
        Console.Out.Flush();
        return code;
    }

    /// <param name="alwaysQuery">Log backups applied: a query is run, since the driver refuses there what it cannot do
    /// (0.8.0 gives the schema of a table but refuses its rows with <c>restore_log=true</c>), and its schema holds the
    /// LSN the log is applied to (0.8.1).</param>
    private static SchemaResult ReadSchema(BackupSession session, string schemaName, string table, bool alwaysQuery = false)
    {
        Schema schema = session.Connection.GetTableSchema(null, schemaName, table);
        string? finishDate = Metadata(schema.Metadata, FinishDateKey);
        string? chain = Metadata(schema.Metadata, ChainKey);
        string? applied = Metadata(schema.Metadata, LogAppliedKey);

        // The version read is in the metadata of a query's schema; GetTableSchema may not carry it.
        if (finishDate is null || alwaysQuery)
        {
            Schema? query = session.Query($"SELECT TOP 0 * FROM {Quote(schemaName)}.{Quote(table)}").Schema;
            finishDate = Metadata(query?.Metadata, FinishDateKey) ?? finishDate;
            chain ??= Metadata(query?.Metadata, ChainKey);
            applied ??= Metadata(query?.Metadata, LogAppliedKey);
        }

        var columns = schema.FieldsList.Select(f => new SchemaColumn
        {
            Name = f.Name,
            Type = Metadata(f.Metadata, TypeKey) ?? string.Empty,
            Nullable = f.IsNullable,
        }).ToArray();

        return new SchemaResult { Ok = true, Columns = columns, BackupFinishDate = finishDate, BackupChain = chain, LogAppliedLsn = applied };
    }

    /// <summary>
    /// Every user table of the backup with what <c>sp_spaceused</c> says of it, and its columns in order: the stored
    /// ones with the type of a table read, the computed ones with their definition (non-persisted ones are not stored).
    /// </summary>
    private static TablesResult ReadTables(BackupSession session)
    {
        // Statistics of every table (ArpeMSBackup 0.4.0+); without them, the tables of sys.tables with a warning;
        // without a catalog at all, a driver older than 0.4.0: say so.
        Schema? statsSchema;
        List<Dictionary<string, object?>> stats;
        string? warning = null;
        bool statsMissing = false;
        try
        {
            (statsSchema, stats) = session.Query("SELECT * FROM arpemsbackup.table_stats");
        }
        catch (Exception statsError) when (!IsLogRefusal(statsError))
        {
            try
            {
                var userTables = session.Query("SELECT * FROM sys.tables");
                statsSchema = userTables.Schema;
                stats = userTables.Rows.Where(r => !Bool(r, "is_ms_shipped")).Select(r => new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["schema_name"] = r.TryGetValue("schema_name", out object? schema) ? schema : null,
                    ["table_name"] = r.TryGetValue("name", out object? name) ? name : null,
                    ["object_id"] = r.TryGetValue("object_id", out object? id) ? id : null,
                    ["create_date"] = r.TryGetValue("create_date", out object? created) ? created : null,
                    ["modify_date"] = r.TryGetValue("modify_date", out object? modified) ? modified : null,
                }).ToList();
                statsMissing = true;
                warning = "The table statistics are not available (" + Describe(statsError) + "): rows and sizes are left empty.";
            }
            catch (Exception)
            {
                return new TablesResult { Ok = false, NeedsNewerDriver = true, Error = "This ArpeMSBackup driver cannot list the tables of a backup: it has no catalog (" + Describe(statsError) + "). ArpeMSBackup 0.4.0 or later is needed." };
            }
        }

        var columns = TryRows(session, "SELECT object_id, name, column_id, is_nullable, is_identity, is_computed FROM sys.columns");
        var computed = TryRows(session, "SELECT object_id, column_id, definition, is_persisted FROM sys.computed_columns");

        var computedByColumn = computed.ToDictionary(r => (Long(r, "object_id"), Long(r, "column_id")));
        var columnsByTable = columns.GroupBy(r => Long(r, "object_id")).ToDictionary(g => g.Key, g => g.OrderBy(r => Long(r, "column_id")).ToList());

        var tables = new List<BackupTable>();
        foreach (var row in stats)
        {
            string schemaName = Text(row, "schema_name");
            string name = Text(row, "table_name");
            long objectId = Long(row, "object_id");
            var table = new BackupTable
            {
                Schema = schemaName,
                Name = name,
                Rows = Long(row, "row_count"),
                ReservedPages = Long(row, "reserved_pages"),
                DataPages = Long(row, "data_pages"),
                IndexPages = Long(row, "index_pages"),
                UnusedPages = Long(row, "unused_pages"),
                Partitions = (int)Long(row, "partition_count"),
                Storage = Text(row, "storage"),
                UnsupportedColumns = row.TryGetValue("unsupported_columns", out object? unsupported) ? unsupported as string : null,
                CreateDate = Date(row, "create_date"),
                ModifyDate = Date(row, "modify_date"),
            };

            // Stored columns: the SQL Server type as a table read spells it.
            var types = new Dictionary<string, (string Type, bool Nullable)>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (Field field in session.Connection.GetTableSchema(null, schemaName, name).FieldsList)
                    types[field.Name] = (Metadata(field.Metadata, TypeKey) ?? string.Empty, field.IsNullable);
            }
            catch (Exception ex)
            {
                table.Error = Describe(ex);
            }

            var list = new List<BackupTableColumn>();

            // Without sys.columns, the columns a table read returns (no computed one).
            var catalogColumns = columnsByTable.TryGetValue(objectId, out var cs) ? cs
                : types.Select(t => new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["name"] = t.Key, ["is_nullable"] = t.Value.Nullable }).ToList();
            foreach (var c in catalogColumns)
            {
                string columnName = Text(c, "name");
                var column = new BackupTableColumn
                {
                    Name = columnName,
                    Nullable = Bool(c, "is_nullable"),
                    Identity = Bool(c, "is_identity"),
                    Computed = Bool(c, "is_computed"),
                };
                if (types.TryGetValue(columnName, out var type))
                {
                    column.Type = type.Type;
                    column.Nullable = type.Nullable;
                }

                if (column.Computed && computedByColumn.TryGetValue((objectId, Long(c, "column_id")), out var definition))
                {
                    column.Definition = definition.TryGetValue("definition", out object? d) ? d as string : null;
                    column.Persisted = Bool(definition, "is_persisted");
                }

                list.Add(column);
            }

            table.Columns = list.ToArray();
            tables.Add(table);
        }

        return new TablesResult
        {
            Ok = true,
            Warning = warning,
            StatsMissing = statsMissing,
            BackupFinishDate = Metadata(statsSchema?.Metadata, FinishDateKey),
            BackupChain = Metadata(statsSchema?.Metadata, ChainKey),
            LogAppliedLsn = Metadata(statsSchema?.Metadata, LogAppliedKey),
            Tables = tables.OrderBy(t => t.Schema, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToArray(),
        };
    }

    /// <summary>The rows of a catalog view, or none when the driver does not have it.</summary>
    private static List<Dictionary<string, object?>> TryRows(BackupSession session, string sql)
    {
        try
        {
            return session.Query(sql).Rows;
        }
        catch (Exception)
        {
            return new List<Dictionary<string, object?>>();
        }
    }

    private static string Text(Dictionary<string, object?> row, string column) => row.TryGetValue(column, out object? v) ? v?.ToString() ?? string.Empty : string.Empty;

    private static long Long(Dictionary<string, object?> row, string column) =>
        row.TryGetValue(column, out object? v) && v is not null ? Convert.ToInt64(v, CultureInfo.InvariantCulture) : 0;

    private static bool Bool(Dictionary<string, object?> row, string column) =>
        row.TryGetValue(column, out object? v) && v switch { bool b => b, long l => l != 0, string s => s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase), _ => false };

    private static string? Date(Dictionary<string, object?> row, string column) =>
        row.TryGetValue(column, out object? v) && v is DateTime d ? d.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) : null;

    private static string Quote(string name) => "[" + name.Replace("]", "]]") + "]";

    private static string? Metadata(IReadOnlyDictionary<string, string>? metadata, string key) =>
        metadata is not null && metadata.TryGetValue(key, out string? value) && !string.IsNullOrEmpty(value) ? value : null;

    private static Dictionary<string, string> Parse(string[] args)
    {
        if (args.Length == 0) throw new ArgumentException(Usage);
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
}
