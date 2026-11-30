using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FastRestore.Core.Backups;
using FastRestore.Core.Engine;
using FastRestore.Core.Restore;
using FastRestore.Core.FastTransfer;
using FastRestore.Core.Restore;
using FastRestore.Core.Sql;
using FastRestore.UI;

namespace FastRestore.UI.Smoke;

/// <summary>A backend with a small, plausible database: three days of backups, a dozen tables, one failing restore.</summary>
internal sealed class FakeBackend : IRestoreBackend
{
    private static readonly Guid Db = Guid.NewGuid();

    public string? SetupProblem => null;

    public FastTransferInstallation? FastTransfer { get; } = FastTransferInstallation.Inspect(
        @"C:\FT\FastTransfer.exe", null,
        p => p.StartsWith(@"C:\FT\", StringComparison.OrdinalIgnoreCase),
        _ => new Version(1, 1, 5));

    public RestoreTarget Source { get; private set; } = new(@"localhost\SS2025", "SalesDb");

    // ---- Backup files picked (the Databases folder) ----

    public BackupFileBrowser FileBrowser { get; set; } = BackupFileBrowser.WindowsExplorer;

    /// <summary>The files read: a full striped over two files and a differential of SalesDb, a full of HrDb, a text file.</summary>
    public Task<SetsResult> ListBackupSetsAsync(IReadOnlyList<string> files, IProgress<IndexProgress>? progress, CancellationToken cancellationToken)
    {
        string full = Guid.NewGuid().ToString().ToUpperInvariant(), family = Db.ToString().ToUpperInvariant();
        string stamp(int days) => DateTime.Today.AddDays(-days).AddHours(2).ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        var rows = new List<BackupSetRow>();
        int media = 0;
        foreach (string file in files)
        {
            string name = Path.GetFileName(file);
            if (name.StartsWith("SalesDb_FULL_1", StringComparison.OrdinalIgnoreCase)) continue; /* stripe 2 carries both */
            media++;
            if (name.StartsWith("SalesDb_FULL", StringComparison.OrdinalIgnoreCase))
                rows.Add(new BackupSetRow { MediaSet = media, FamilyCount = 2, Files = string.Join(";", files.Where(f => Path.GetFileName(f).StartsWith("SalesDb_FULL", StringComparison.OrdinalIgnoreCase))),
                    Position = 1, Kind = "full", Usable = true, Complete = true, BackupSetGuid = full, FamilyGuid = family, DatabaseName = "SalesDb", ServerName = @"SQL2019\PROD", FinishDate = stamp(3) });
            else if (name.StartsWith("SalesDb_DIFF", StringComparison.OrdinalIgnoreCase))
                rows.Add(new BackupSetRow { MediaSet = media, FamilyCount = 1, Files = file, Position = 1, Kind = "differential", Usable = true, Complete = true,
                    BackupSetGuid = Guid.NewGuid().ToString(), DifferentialBaseGuid = full, FamilyGuid = family, DatabaseName = "SalesDb", FinishDate = stamp(1) });
            else if (name.StartsWith("HrDb", StringComparison.OrdinalIgnoreCase))
                rows.Add(new BackupSetRow { MediaSet = media, FamilyCount = 1, Files = file, Position = 1, Kind = "full", Usable = true, Complete = true,
                    BackupSetGuid = Guid.NewGuid().ToString(), FamilyGuid = Guid.NewGuid().ToString(), DatabaseName = "HrDb", FinishDate = stamp(2) });
            else
                rows.Add(new BackupSetRow { MediaSet = media, FamilyCount = 1, Files = file });
        }

        return Task.FromResult(new SetsResult { Ok = true, Sets = rows.ToArray() });
    }

    public BackupFileState FileState(string path) => new(true, DateTime.Today, 3_100_000_000);

    public void UseSourceDatabase(string database) => Source = new RestoreTarget(Source.Server, database);

    public Task<IReadOnlyList<string>> ServerDrivesAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>(new[] { @"C:\", @"D:\" });

    public Task<IReadOnlyList<ServerFileEntry>> ServerDirectoryAsync(string path, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ServerFileEntry>>(path.Equals(@"D:\Backups\", StringComparison.OrdinalIgnoreCase)
            ? new[] { new ServerFileEntry("old", true), new ServerFileEntry("SalesDb_FULL_1.bak", false, 27_600_000_000), new ServerFileEntry("SalesDb_FULL_2.bak", false, 27_600_000_000),
                      new ServerFileEntry("SalesDb_DIFF_1.bak", false, 3_100_000_000), new ServerFileEntry("readme.txt", false, 1_200) }
            : new[] { new ServerFileEntry("Backups", true), new ServerFileEntry("Data", true) });

    /// <summary>Tables restored by the fake runs: they exist afterwards, created by FastRestore.</summary>
    private readonly List<(string Database, string Schema, string Name)> _restored = new();

    public Task<IReadOnlyList<string>> ListDatabasesAsync(string server, CancellationToken cancellationToken) =>
        server.IndexOf("nowhere", StringComparison.OrdinalIgnoreCase) >= 0
            ? throw new InvalidOperationException("A network-related or instance-specific error occurred.")
            : Task.FromResult<IReadOnlyList<string>>(new[] { "SalesDb", "SalesDb_copy" });

    /// <summary>SalesDb has PRIMARY and ARCHIVE; SalesDb_copy only PRIMARY.</summary>
    public Task<IReadOnlyList<string>> ListFilegroupsAsync(RestoreTarget target, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>(target.Database == "SalesDb" ? new[] { "PRIMARY", "ARCHIVE" } : new[] { "PRIMARY" });

    /// <summary>The SQL run, to check the DDL of the storage options.</summary>
    public List<string> Sql { get; } = new();

    /// <summary>SalesDb has dbo, Sales and archive; SalesDb_copy only dbo.</summary>
    public Task<IReadOnlyList<string>> ListSchemasAsync(RestoreTarget target, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>(target.Database == "SalesDb" ? new[] { "archive", "dbo", "Sales" } : new[] { "dbo" });

    public string LogDirectory { get; } = Path.Combine(Path.GetTempPath(), "FastRestore.Smoke");

    public Task<string?> GetRemoteWarningAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    public Task<IReadOnlyList<RestorePoint>> LoadRestorePointsAsync(bool withLogs, CancellationToken cancellationToken)
    {
        var sets = new List<BackupSetRecord>();
        var families = new List<MediaFamilyRecord>();
        int id = 0;
        BackupSetRecord Add(char type, DateTime finish, string file, BackupSetRecord? baseFull = null)
        {
            var set = new BackupSetRecord
            {
                DatabaseName = "SalesDb", SetId = ++id, BackupSetUuid = Guid.NewGuid(), DatabaseGuid = Db, Type = type, FinishDate = finish,
                StartDate = finish.AddMinutes(-7), Position = 1, MediaSetId = id, DifferentialBaseGuid = baseFull?.BackupSetUuid,
                CompressedSize = type == 'L' ? 42_000_000 : type == 'I' ? 3_100_000_000 : 55_200_000_000, BackupSize = type == 'I' ? 3_400_000_000 : 61_000_000_000, ServerName = @"SQL2019\PROD", SoftwareVersion = "15.0.4430",
                // LSNs follow the time: a backup ends where the log has got to, a log backup starts where the one before ended
                LastLsn = Lsn(finish),
            };
            sets.Add(set);
            families.Add(new MediaFamilyRecord { MediaSetId = id, FamilySequenceNumber = 1, DeviceType = 2, PhysicalDeviceName = file });
            return set;
        }

        DateTime day = DateTime.Today.AddDays(-3);
        var full = Add('D', day.AddHours(2), @"D:\Backups\SalesDb_FULL.bak");
        Add('I', day.AddDays(1).AddHours(2), @"D:\Backups\SalesDb_DIFF_1.bak", full);
        Add('I', day.AddDays(2).AddHours(2), @"D:\Backups\SalesDb_DIFF_2.bak", full);
        Add('I', day.AddDays(2).AddHours(14), @"D:\Backups\SalesDb_DIFF_3.bak", full);

        // A log backup every 30 minutes from the full backup on, in another folder; one of them is lost (the chain breaks
        // until the next differential backup).
        DateTime previous = day.AddHours(2).AddMinutes(-7);
        DateTime lost = day.AddDays(1).AddHours(17);
        for (DateTime t = day.AddHours(2).AddMinutes(30); t <= DateTime.Today.AddHours(20); t = t.AddMinutes(30))
        {
            BackupSetRecord log = Add('L', t, $@"D:\Backups\LOG\SalesDb_LOG_{t:yyyyMMdd_HHmm}.trn");
            log.FirstLsn = Lsn(previous);
            log.StartDate = t.AddSeconds(-4);
            previous = t;
        }

        IReadOnlyList<RestorePoint> points = RestorePointPlanner.Plan(sets, families,
            p => p.EndsWith("DIFF_3.bak") || p.EndsWith($"LOG_{lost:yyyyMMdd_HHmm}.trn") ? BackupFileState.Missing : new BackupFileState(true, null, p.EndsWith("FULL.bak") ? 55_200_000_000 : p.EndsWith(".trn") ? 42_000_000 : 3_100_000_000),
            "SalesDb", Db, withLogs: withLogs);
        return Task.FromResult(points);
    }

    private static decimal Lsn(DateTime time) => 1000m * 1_000_000_000_000_000m + (decimal)(long)(time - DateTime.Today.AddDays(-10)).TotalSeconds * 100_000m + 1;

    public Task<bool> ObjectExistsAsync(RestoreTarget target, string schema, string name, CancellationToken cancellationToken) =>
        Task.FromResult(_restored.Any(r => r.Database == target.Database && r.Schema == schema && r.Name == name));

    public Task<long?> LiveRowCountAsync(string schema, string table, CancellationToken cancellationToken) => Task.FromResult<long?>(8_412_905);

    public Task<IReadOnlyList<LiveColumn>> LiveColumnsAsync(string schema, string table, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<LiveColumn>>(new[] { new LiveColumn("OrderId", false, false, null), new LiveColumn("Total", true, false, "([Qty]*[Price])") });

    /// <summary>The first read of the backup "indexes" it for a few seconds, with progress; the next ones are immediate.</summary>
    public bool Indexed { get; set; }

    /// <summary>"nocatalog": a driver older than 0.4.0; "nostats": the tables without statistics.</summary>
    public string TablesMode { get; set; } = "normal";

    private async Task IndexAsync(IProgress<IndexProgress>? progress, CancellationToken cancellationToken)
    {
        if (Indexed) return;
        const long total = 17_343_722_623;
        for (int i = 1; i <= 40; i++)
        {
            await Task.Delay(100, cancellationToken);
            progress?.Report(new IndexProgress { Phase = "indexing", BytesDone = total * i / 40, BytesTotal = total, FilesDone = 0, FilesTotal = 1 });
        }

        Indexed = true;
    }

    public async Task<SchemaResult> ReadBackupSchemaAsync(RestorePoint point, string schema, string table, IProgress<IndexProgress>? progress, CancellationToken cancellationToken)
    {
        await IndexAsync(progress, cancellationToken);
        return new SchemaResult
        {
            Ok = true,
            BackupFinishDate = point.FinishDate.ToString("yyyy-MM-dd HH:mm:ss"),
            Columns = new[] { new SchemaColumn { Name = "OrderId", Type = "int" }, new SchemaColumn { Name = "Qty", Type = "int" }, new SchemaColumn { Name = "Price", Type = "money" } },
        };
    }

    public async Task<TablesResult> ListBackupTablesAsync(RestorePoint point, IProgress<IndexProgress>? progress, CancellationToken cancellationToken)
    {
        await IndexAsync(progress, cancellationToken);
        if (TablesMode == "nocatalog")
        {
            return new TablesResult
            {
                Ok = false,
                NeedsNewerDriver = true,
                Error = "This ArpeMSBackup driver cannot list the tables of a backup: it has no catalog ([ArpeMSBackup] table arpemsbackup.table_stats not found in the version read (full backup AdventureWorks2025_src.bak, set 1)). ArpeMSBackup 0.4.0 or later is needed. Driver used: C:\\FT\\runtimes\\win-x64\\native\\arpemsbackup_adbc_driver.dll, bundled with C:\\FT\\FastTransfer.exe. FastRestore needs a FastTransfer that bundles ArpeMSBackup 0.4.0 or later: update FastTransfer, or set FastTransfer.exe in the FastRestore options to a newer one.",
            };
        }

        BackupTable Table(string schema, string name, long rows, long reserved, string storage = "clustered", string? unsupported = null, string? extraType = null) => new()
        {
            Schema = schema, Name = name, Rows = rows, ReservedPages = reserved, DataPages = reserved * 8 / 10, IndexPages = reserved / 10, UnusedPages = reserved / 10,
            Partitions = 1, Storage = storage, UnsupportedColumns = unsupported, CreateDate = "2020-12-06T17:09:00", ModifyDate = "2026-09-21T18:15:00",
            Columns = new[]
            {
                new BackupTableColumn { Name = "Id", Type = "int", Identity = true },
                new BackupTableColumn { Name = "Code", Type = "varchar(20)" },
                new BackupTableColumn { Name = "Amount", Type = "decimal(19,4)", Nullable = true },
                new BackupTableColumn { Name = "Level", Computed = true, Definition = "([Amount]*(2))", Nullable = true },
            }.Concat(extraType is null ? Array.Empty<BackupTableColumn>() : new[] { new BackupTableColumn { Name = "Extra", Type = extraType, Nullable = true } }).ToArray(),
        };

        return new TablesResult
        {
            Ok = true,
            StatsMissing = TablesMode == "nostats",
            Warning = TablesMode == "nostats" ? "The table statistics are not available ([ArpeMSBackup] table arpemsbackup.table_stats not found): rows and sizes are left empty." : null,
            BackupFinishDate = point.FinishDate.ToString("yyyy-MM-dd HH:mm:ss"),
            Tables = new[]
            {
                Table("dbo", "StockLevels", 612_408, 4032), Table("dbo", "PriceLists", 38, 2), Table("dbo", "PriceListItems", 1_102_388, 8602),
                Table("dbo", "Employees", 2_310, 235), Table("dbo", "Departments", 41, 2), Table("dbo", "Documents", 184_220, 913_000, "heap", "[{\"column\":\"Body\",\"type\":\"json\"}]"),
                Table("dbo", "Settings", 87, 5), Table("Sales", "Orders", 8_412_905, 263_000), Table("Sales", "OrderLines", 28_904_117, 1_800_000),
                Table("Sales", "Customers", 98_210, 1_800, "clustered", extraType: "xml"), Table("Sales", "Returns", 1_020, 40),
            },
        };
    }

    public Task<IReadOnlyList<DatabaseFileRecord>> BackupFilesAsync(BackupSetRecord set, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DatabaseFileRecord>>(new[]
        {
            new DatabaseFileRecord { LogicalName = "SalesDb", PhysicalName = @"D:\Data\SalesDb.mdf", FileType = 'D', FileGroup = "PRIMARY", FileSize = 96L << 30, BackupSize = 61L << 30 },
            new DatabaseFileRecord { LogicalName = "SalesDb_Archive", PhysicalName = @"E:\Data\SalesDb_Archive.ndf", FileType = 'D', FileGroup = "ARCHIVE", FileSize = 32L << 30, BackupSize = 14L << 30 },
            new DatabaseFileRecord { LogicalName = "SalesDb_log", PhysicalName = @"L:\Log\SalesDb_log.ldf", FileType = 'L', FileSize = 8L << 30 },
        });

    public Task<IReadOnlyList<ExistingObject>> ExistingObjectsAsync(RestoreTarget target, CancellationToken cancellationToken)
    {
        string suffix = "_restore_" + DateTime.Today.AddDays(-1).ToString("yyyyMMdd");
        var existing = target.Database != "SalesDb" ? new List<ExistingObject>() : new List<ExistingObject>
        {
            new("Sales", "Orders" + suffix, fromFastRestore: true),
            new("Sales", "Returns" + suffix, fromFastRestore: false),
        };
        existing.AddRange(_restored.Where(r => r.Database == target.Database).Select(r => new ExistingObject(r.Schema, r.Name, fromFastRestore: true)));
        return Task.FromResult<IReadOnlyList<ExistingObject>>(existing);
    }

    public Task ExecuteSqlAsync(RestoreTarget target, string sql, CancellationToken cancellationToken)
    {
        lock (Sql) Sql.Add(sql);

        // DropCreated: the table restored earlier is gone.
        var drop = System.Text.RegularExpressions.Regex.Match(sql, @"DROP TABLE \[(?<schema>[^\]]+)\]\.\[(?<name>[^\]]+)\]");
        if (drop.Success)
            lock (_restored) _restored.RemoveAll(r => r.Database == target.Database && r.Schema == drop.Groups["schema"].Value && r.Name == drop.Groups["name"].Value);
        return Task.Delay(50, cancellationToken);
    }

    /// <summary>The rows the fake FastTransfer says it loaded into Customers.</summary>
    public const long CustomersRowsLoaded = 98_765;

    public async Task<int> RunFastTransferAsync(IReadOnlyList<string> arguments, string logFile, Action<string> output, CancellationToken cancellationToken)
    {
        string table = arguments[arguments.ToList().IndexOf("--sourcetable") + 1];
        for (int i = 0; i < 5; i++)
        {
            await Task.Delay(150, cancellationToken);
            await Task.Run(() => output($"INFORMATION -|- {table} -|- step {i + 1}"), cancellationToken);
        }

        string Value(string option) => arguments[arguments.ToList().IndexOf(option) + 1];
        lock (Sql) Sql.Add("LOAD " + Value("--targettable") + " " + string.Join(" ", arguments));
        if (table == "OrderLines") return 1;

        // FastTransfer's totals, for one table: the others keep the rows of the backup statistics.
        if (table == "Customers") await Task.Run(() => output("12:00:00 INF Total rows : " + CustomersRowsLoaded.ToString(System.Globalization.CultureInfo.InvariantCulture)), cancellationToken);
        lock (_restored) _restored.Add((Value("--targetdatabase"), Value("--targetschema"), Value("--targettable")));
        return 0;
    }

    public void OpenOptions()
    {
    }

    /// <summary>The summaries written to Output › FastRestore.</summary>
    public List<string> Reports { get; } = new();

    public void Report(string summary)
    {
        lock (Reports) Reports.Add(summary);
    }

    public FastRestore.Core.AboutInfo About() => new()
    {
        ExtensionVersion = "0.2.0-smoke",
        PackageVersion = "0.2.0",
        Build = "SSMS 21/22",
        SsmsVersion = "22.11.12306.390",
        Runtime = ".NET Framework 4.8.9310.0, 64-bit",
        Windows = "Microsoft Windows 10.0.26300 (X64)",
        FastTransferPath = @"C:\Users\smoke\Tools\FT\FastTransfer.exe",
        FastTransferFound = true,
        FastTransferVersion = new Version(1, 1, 1, 0),
        SignatureValid = true,
        Signer = "CN=Architecture & Performance, O=Architecture & Performance, C=FR",
        LicensePath = @"C:\Users\smoke\Tools\FT\FastTransfer.lic",
        DriverPath = @"C:\Users\smoke\AppData\Local\FastRestore\drivers\Z9InHszQwBNL\arpemsbackup_adbc_driver.dll",
        DriverHash = "1a2b3c4d5e6f",
        PrivateFolders = new[]
        {
            new KeyValuePair<string, string>(@"C:\Users\smoke\AppData\Local", "%LOCALAPPDATA%"),
            new KeyValuePair<string, string>(@"C:\Users\smoke", "%USERPROFILE%"),
        },
        UserName = "smoke",
    };
}
