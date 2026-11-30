using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Apache.Arrow;
using Apache.Arrow.Adbc;
using Apache.Arrow.Adbc.C;
using Apache.Arrow.Ipc;
using Apache.Arrow.Types;

namespace FastRestore.Engine;

/// <summary>A backup opened with the ArpeMSBackup driver: one database, one connection.</summary>
internal sealed class BackupSession : IDisposable
{
    private readonly AdbcDriver _driver;
    private readonly AdbcDatabase _database;

    public BackupSession(string driverPath, string license, string directory, string? files, string? restorePoint, string? indexDirectory = null, string? restoreLog = null)
        : this(driverPath, Options(license, directory, files, restorePoint, indexDirectory, restoreLog))
    {
    }

    public BackupSession(string driverPath, Dictionary<string, string> options)
    {
        if (!File.Exists(driverPath)) throw new ArgumentException($"Driver not found: {driverPath}");

        // The driver's own directory first for anything it loads next to it.
        SetDllDirectory(Path.GetDirectoryName(Path.GetFullPath(driverPath)));
        _driver = CAdbcDriverImporter.Load(Path.GetFullPath(driverPath));
        try
        {
            _database = _driver.Open(options);
            Connection = _database.Connect(new Dictionary<string, string>());
        }
        catch
        {
            _database?.Dispose();
            _driver.Dispose();
            throw;
        }
    }

    public AdbcConnection Connection { get; }

    /// <summary>The database options of a backup open (the warm-up uses the same, to index the same files).</summary>
    /// <param name="restoreLog"><c>false</c>: the log backups among the files are never applied to a table (driver 0.8.0+;
    /// an older driver refuses the option, so it is given only when the caller knows the driver has it).</param>
    public static Dictionary<string, string> Options(string license, string directory, string? files, string? restorePoint, string? indexDirectory = null, string? restoreLog = null)
    {
        var options = new Dictionary<string, string>
        {
            ["adbc.arpemsbackup.path"] = directory,
            ["arpeio.adbc.license_file"] = license,
        };

        // Without file names, the path is the files themselves, full paths separated by ';'.
        if (!string.IsNullOrWhiteSpace(files)) options["adbc.arpemsbackup.file"] = files!;
        if (!string.IsNullOrWhiteSpace(restorePoint)) options["adbc.arpemsbackup.restore_point"] = restorePoint!;
        if (!string.IsNullOrWhiteSpace(indexDirectory)) options["adbc.arpemsbackup.index_dir"] = indexDirectory!;
        if (!string.IsNullOrWhiteSpace(restoreLog)) options["adbc.arpemsbackup.restore_log"] = restoreLog!;
        return options;
    }

    /// <summary>
    /// The options that list the backup sets of files the user picked, in any directories (driver 0.7.0+,
    /// <c>adbc.arpemsbackup.open=sets</c>): the files are read and their index saved when they have none.
    /// </summary>
    public static Dictionary<string, string> SetsOptions(string license, IEnumerable<string> paths, string? indexDirectory = null)
    {
        var options = new Dictionary<string, string>
        {
            ["adbc.arpemsbackup.path"] = string.Join(";", paths),
            ["adbc.arpemsbackup.open"] = "sets",
            ["arpeio.adbc.license_file"] = license,
        };
        if (!string.IsNullOrWhiteSpace(indexDirectory)) options["adbc.arpemsbackup.index_dir"] = indexDirectory!;
        return options;
    }

    /// <summary>Runs a query and returns its schema and rows, each row by column name.</summary>
    public (Schema? Schema, List<Dictionary<string, object?>> Rows) Query(string sql)
    {
        using AdbcStatement statement = Connection.CreateStatement();
        statement.SqlQuery = sql;
        QueryResult result = statement.ExecuteQuery();
        var rows = new List<Dictionary<string, object?>>();
        using IArrowArrayStream? stream = result.Stream;
        if (stream is null) return (null, rows);

        while (true)
        {
            using RecordBatch? batch = stream.ReadNextRecordBatchAsync().AsTask().GetAwaiter().GetResult();
            if (batch is null) break;
            for (int r = 0; r < batch.Length; r++)
            {
                var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                for (int c = 0; c < batch.ColumnCount; c++) row[batch.Schema.GetFieldByIndex(c).Name] = Value(batch.Column(c), r);
                rows.Add(row);
            }
        }

        return (stream.Schema, rows);
    }

    /// <summary>A cell as a .NET value: integers as long, texts as string, booleans, timestamps and dates as DateTime.</summary>
    public static object? Value(IArrowArray array, int index)
    {
        if (array.IsNull(index)) return null;
        return array switch
        {
            StringArray a => a.GetString(index),
            BooleanArray a => a.GetValue(index),
            Int8Array a => (long?)a.GetValue(index),
            Int16Array a => (long?)a.GetValue(index),
            Int32Array a => (long?)a.GetValue(index),
            Int64Array a => a.GetValue(index),
            UInt8Array a => (long?)a.GetValue(index),
            UInt16Array a => (long?)a.GetValue(index),
            UInt32Array a => (long?)a.GetValue(index),
            UInt64Array a => (long?)a.GetValue(index),
            DoubleArray a => a.GetValue(index),
            FloatArray a => (double?)a.GetValue(index),
            Decimal128Array a => a.GetValue(index),
            TimestampArray a => a.GetTimestamp(index)?.DateTime,
            Date32Array a => a.GetDateTime(index),
            Date64Array a => a.GetDateTime(index),
            BinaryArray a => Convert.ToBase64String(a.GetBytes(index).ToArray()),
            _ => array.Data.DataType.TypeId.ToString(),
        };
    }

    public void Dispose()
    {
        Connection.Dispose();
        _database.Dispose();
        _driver.Dispose();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string? path);
}
