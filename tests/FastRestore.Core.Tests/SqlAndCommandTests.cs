using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FastRestore.Core.Backups;
using FastRestore.Core.Engine;
using FastRestore.Core.FastTransfer;
using FastRestore.Core.Sql;
using Xunit;

namespace FastRestore.Core.Tests;

public class SqlAndCommandTests
{
    [Theory]
    [InlineData("Orders", "[Orders]")]
    [InlineData("a]b", "[a]]b]")]
    [InlineData("O'Brien", "[O'Brien]")]
    public void Quote(string name, string expected) => Assert.Equal(expected, SqlIdentifier.Quote(name));

    [Fact]
    public void Literal_doubles_quotes() => Assert.Equal("N'O''Brien'", SqlIdentifier.Literal("O'Brien"));

    [Fact]
    public void Suffix_tokens_use_the_restore_point_date()
    {
        var point = new DateTime(2026, 11, 20, 13, 5, 0);
        Assert.Equal("Orders_restore_20261120", RestoreNaming.TargetName("Orders", RestoreNaming.DefaultSuffix, point, out var problem));
        Assert.Null(problem);
        Assert.Equal("_r_20261120_1305", RestoreNaming.ExpandSuffix("_r_{yyyyMMdd_HHmm}", point));
        Assert.Equal("_r_1305", RestoreNaming.ExpandSuffix("_r_{HHmm}", point));
    }

    [Theory]
    [InlineData("")]
    [InlineData("_restore_{yyyy}")]
    [InlineData("_restore; DROP TABLE x")]
    [InlineData("_rest ore")]
    [InlineData("_]")]
    public void Bad_suffixes(string suffix) => Assert.NotNull(RestoreNaming.CheckSuffix(suffix));

    [Fact]
    public void Name_too_long()
    {
        Assert.Null(RestoreNaming.TargetName(new string('t', 120), RestoreNaming.DefaultSuffix, DateTime.Now, out var problem));
        Assert.NotNull(problem);
    }

    [Theory]
    [InlineData("int", "int")]
    [InlineData("decimal(10,2)", "decimal(10,2)")]
    [InlineData("NVARCHAR(MAX)", "nvarchar(max)")]
    [InlineData("datetime2(7)", "datetime2(7)")]
    [InlineData("varbinary(8000)", "varbinary(8000)")]
    [InlineData("timestamp", "binary(8)")]
    [InlineData("rowversion", "binary(8)")]
    [InlineData("xml(CONTENT dbo.Schemas)", "xml")]
    [InlineData("vector(3)", "vector(3)")]
    public void Supported_types(string source, string target) => Assert.Equal(target, SqlTypes.TargetType(source));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("json")]
    [InlineData("int); DROP TABLE x; --")]
    [InlineData("dbo.MyType")]
    [InlineData("varchar(99999)")]
    public void Refused_types(string? source) => Assert.Null(SqlTypes.TargetType(source));

    [Fact]
    public void Create_heap()
    {
        var columns = new[] { new BackupColumn("Id", "int", false), new BackupColumn("Na]me", "nvarchar(50)", true) };
        string sql = TableDdl.CreateHeap("dbo", "Orders_restore_20261120", columns, "Sales full 2026-11-20 01:00");

        Assert.Contains("CREATE TABLE [dbo].[Orders_restore_20261120] (", sql);
        Assert.Contains("[Id] int NOT NULL,", sql);
        Assert.Contains("[Na]]me] nvarchar(50) NULL", sql);
        Assert.Contains("IF OBJECT_ID(N'[dbo].[Orders_restore_20261120]') IS NOT NULL", sql);
        Assert.Contains("@name = N'FastRestore.Source'", sql);
    }

    [Fact]
    public void Create_heap_refuses_unsupported_types()
    {
        var columns = new[] { new BackupColumn("Doc", "json", true) };
        Assert.Throws<NotSupportedException>(() => TableDdl.CreateHeap("dbo", "t", columns, "x"));
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("with space", "\"with space\"")]
    [InlineData(@"D:\Backups dir\", "\"D:\\Backups dir\\\\\"")]
    [InlineData(@"D:\NoSpace\", @"D:\NoSpace\")]
    [InlineData("a\"b", "\"a\\\"b\"")]
    [InlineData("", "\"\"")]
    public void Windows_quoting(string argument, string expected) => Assert.Equal(expected, CommandLine.Quote(argument));

    private static RestorePoint Point(params string[] files)
    {
        var sets = new List<BackupSetRecord>();
        var families = new List<MediaFamilyRecord>();
        var set = new BackupSetRecord { DatabaseName = "Sales", BackupSetUuid = Guid.NewGuid(), Type = 'D', FinishDate = new DateTime(2026, 11, 20, 1, 0, 0), Position = 1, MediaSetId = 1 };
        sets.Add(set);
        for (int i = 0; i < files.Length; i++) families.Add(new MediaFamilyRecord { MediaSetId = 1, FamilySequenceNumber = i + 1, DeviceType = 2, PhysicalDeviceName = files[i] });
        return RestorePointPlanner.Plan(sets, families, _ => new BackupFileState(true, set.FinishDate), "Sales", null).Single();
    }

    [Fact]
    public void FastTransfer_arguments()
    {
        var request = new FastTransferRequest
        {
            Point = Point(@"D:\Backups\Sales\s1.bak", @"D:\Backups\Sales\s2.bak"),
            SourceSchema = "dbo",
            SourceTable = "Orders",
            TargetServer = @"localhost\SS2025",
            TargetDatabase = "Sales",
            TargetSchema = "dbo",
            TargetTable = "Orders_restore_20261120",
            LicensePath = @"C:\FT\FastTransfer.lic",
            ExpectedRows = 15_000_000,
        };

        var args = FastTransferCommand.Arguments(request).ToList();
        string Value(string option) => args[args.IndexOf(option) + 1];

        Assert.Equal("backup_mssql", Value("--sourceconnectiontype"));
        Assert.Equal(@"D:\Backups\Sales", Value("--sourceserver"));
        Assert.Equal("s1.bak;s2.bak", Value("--sourcedatabase"));
        Assert.Equal("adbc_mssql", Value("--targetconnectiontype"));
        Assert.Contains("--targettrusted", args);
        Assert.Equal("Truncate", Value("--loadmode"));
        Assert.Equal("Name", Value("--mapmethod"));
        Assert.Equal("Physical", Value("--method"));
        Assert.Equal("-2", Value("--degree"));
        Assert.Equal(@"C:\FT\FastTransfer.lic", Value("--license"));
        Assert.Matches("^FR-[0-9a-f]{8}$", Value("--runid"));
        Assert.Equal(request.RunId, Value("--runid"));
        Assert.Equal($"FastRestore_Sales_dbo.Orders_{request.RunId}.log", FastTransferCommand.LogFileName(request));
        Assert.NotEqual(request.RunId, new FastTransferRequest().RunId);

        request.ExpectedRows = 10;
        args = FastTransferCommand.Arguments(request).ToList();
        Assert.Equal("None", Value("--method"));
        Assert.DoesNotContain("--degree", args);

        // A degree chosen for the table wins over the rows: 1 is one stream, another value runs in parallel.
        request.ExpectedRows = 15_000_000;
        request.Degree = 1;
        args = FastTransferCommand.Arguments(request).ToList();
        Assert.Equal("None", Value("--method"));
        Assert.DoesNotContain("--degree", args);

        request.ExpectedRows = 10;
        request.Degree = -3;
        args = FastTransferCommand.Arguments(request).ToList();
        Assert.Equal("Physical", Value("--method"));
        Assert.Equal("-3", Value("--degree"));
    }

    [Fact]
    public void The_log_is_kept_out_of_the_table_when_FastTransfer_knows_the_option()
    {
        var request = new FastTransferRequest
        {
            Point = Point(@"D:\Backups\Sales\s1.bak", @"D:\Backups\Sales\s2.bak"),
            SourceSchema = "dbo", SourceTable = "Orders",
            TargetServer = @"localhost\SS2025", TargetDatabase = "Sales", TargetSchema = "dbo", TargetTable = "Orders_r",
            LicensePath = @"C:\FT\FastTransfer.lic",
        };

        // An older driver refuses an option it does not know: nothing changes for it.
        Assert.DoesNotContain("--sourceconnectstring", FastTransferCommand.Arguments(request));

        request.KeepLogOut = true;
        var args = FastTransferCommand.Arguments(request).ToList();
        Assert.Equal(
            @"adbc.arpemsbackup.path=D:\Backups\Sales;adbc.arpemsbackup.file=""s1.bak;s2.bak"";adbc.arpemsbackup.restore_log=false",
            args[args.IndexOf("--sourceconnectstring") + 1]);
        Assert.DoesNotContain("--sourceserver", args); // FastTransfer refuses it with --sourceconnectstring
        Assert.Equal("s1.bak;s2.bak", args[args.IndexOf("--sourcedatabase") + 1]);

        Assert.Equal(@"adbc.arpemsbackup.path=D:\b;adbc.arpemsbackup.file=a.bak;adbc.arpemsbackup.restore_log=false", FastTransferCommand.SourceConnectString(@"D:\b", "a.bak"));
    }

    [Fact]
    public void A_log_point_gives_its_files_by_their_paths_and_asks_for_the_log()
    {
        var sets = new List<BackupSetRecord>();
        var families = new List<MediaFamilyRecord>();
        BackupSetRecord Add(char type, int id, string file, decimal? first, decimal last)
        {
            var set = new BackupSetRecord { DatabaseName = "Sales", SetId = id, BackupSetUuid = Guid.NewGuid(), Type = type, FinishDate = new DateTime(2026, 11, 20, id, 0, 0), Position = 1, MediaSetId = id, FirstLsn = first, LastLsn = last };
            sets.Add(set);
            families.Add(new MediaFamilyRecord { MediaSetId = id, FamilySequenceNumber = 1, DeviceType = 2, PhysicalDeviceName = file });
            return set;
        }

        Add('D', 1, @"D:\Backups\FULL\s.bak", 95, 100);
        Add('L', 2, @"D:\Backups\LOG\s1.trn", 90, 150);
        BackupSetRecord last = Add('L', 3, @"D:\Backups\LOG\s2.trn", 150, 200);
        RestorePoint point = RestorePointPlanner.Plan(sets, families, _ => new BackupFileState(true, new DateTime(2026, 11, 21)), "Sales", null, withLogs: true).Single(p => p.Set == last);

        var request = new FastTransferRequest
        {
            Point = point, SourceSchema = "dbo", SourceTable = "Orders",
            TargetServer = @"localhost\SS2025", TargetDatabase = "Sales", TargetSchema = "dbo", TargetTable = "Orders_r", LicensePath = @"C:\FT\FastTransfer.lic",
        };
        var args = FastTransferCommand.Arguments(request).ToList();
        Assert.Equal(
            @"adbc.arpemsbackup.path=""D:\Backups\FULL\s.bak;D:\Backups\LOG\s1.trn;D:\Backups\LOG\s2.trn"";adbc.arpemsbackup.restore_log=true",
            args[args.IndexOf("--sourceconnectstring") + 1]);
        Assert.DoesNotContain("--sourceserver", args);
        Assert.Equal("s.bak", args[args.IndexOf("--sourcedatabase") + 1]);

        // The driver names the full backup the log is applied to, not the log backup chosen.
        Assert.Null(VersionCheck.Problem("2026-11-20 01:00:00", point));
        Assert.Contains("not the full backup the log backups are applied to", VersionCheck.Problem("2026-11-19 01:00:00", point));
    }

    [Fact]
    public void The_log_must_be_applied_up_to_the_log_backup_chosen()
    {
        var full = new BackupSetRecord { DatabaseName = "Sales", SetId = 1, BackupSetUuid = Guid.NewGuid(), Type = 'D', FinishDate = new DateTime(2026, 11, 20, 1, 0, 0), Position = 1, MediaSetId = 1, FirstLsn = 46000000030000001m, LastLsn = 46000000036000001m };
        var log = new BackupSetRecord { DatabaseName = "Sales", SetId = 2, BackupSetUuid = Guid.NewGuid(), Type = 'L', FinishDate = new DateTime(2026, 11, 20, 2, 0, 0), Position = 1, MediaSetId = 2, FirstLsn = 46000000030000001m, LastLsn = 46000000040200001m };
        var families = new List<MediaFamilyRecord>
        {
            new() { MediaSetId = 1, FamilySequenceNumber = 1, DeviceType = 2, PhysicalDeviceName = @"D:\b\s.bak" },
            new() { MediaSetId = 2, FamilySequenceNumber = 1, DeviceType = 2, PhysicalDeviceName = @"D:\b\s1.trn" },
        };
        RestorePoint point = RestorePointPlanner.Plan(new[] { full, log }, families, _ => new BackupFileState(true, new DateTime(2026, 11, 21)), "Sales", null, withLogs: true).Single(p => p.Set == log);
        Assert.True(point.IsRestorable, point.Describe());

        // msdb's last_lsn 46000000040200001 is 0000002E:00000192:0001, the record after the last one of the log backup.
        Assert.Equal(46000000040200001m, BackupFileSets.HexLsn("0000002E:00000192:0001"));
        Assert.Null(BackupFileSets.HexLsn("not an LSN"));
        Assert.Null(VersionCheck.Problem("2026-11-20 01:00:00", point, "0000002E:00000191:0003"));
        Assert.Null(VersionCheck.Problem("2026-11-20 01:00:00", point, null)); // a driver that does not say
        Assert.Contains("past the end of the log backup chosen", VersionCheck.Problem("2026-11-20 01:00:00", point, "0000002E:00000192:0001"));
        Assert.Contains("before the log backup chosen", VersionCheck.Problem("2026-11-20 01:00:00", point, "0000002D:00000010:0001"));

        // A full or differential point: the LSN is not looked at.
        Assert.Null(VersionCheck.Problem("2026-11-20 01:00:00", Point(@"D:\Backups\Sales\s1.bak"), "0000002E:00000192:0001"));
    }

    [Theory]
    [InlineData("1.1.3.0", false)]
    [InlineData("1.1.4.0", true)]
    [InlineData("1.2.0.0", true)]
    public void FastTransfer_1_1_4_knows_restore_log(string version, bool expected)
    {
        var installation = FastTransferInstallation.Inspect(@"C:\FT\FastTransfer.exe", null, _ => true, _ => Version.Parse(version));
        Assert.True(installation.IsUsable);
        Assert.Equal(expected, installation.KeepsLogOut);
    }

    [Theory]
    [InlineData("1.1.4.0", false)] // ArpeMSBackup 0.8.0 knows restore_log and refuses true
    [InlineData("1.1.5.0", true)]
    [InlineData("1.2.0.0", true)]
    public void FastTransfer_1_1_5_applies_log_backups(string version, bool expected)
    {
        var installation = FastTransferInstallation.Inspect(@"C:\FT\FastTransfer.exe", null, _ => true, _ => Version.Parse(version));
        Assert.Equal(expected, installation.AppliesLog);
    }

    [Fact]
    public void FastTransfer_log_settings_are_valid_json_with_a_short_console_line()
    {
        using var json = System.Text.Json.JsonDocument.Parse(FastTransferLogSettings.Json);
        var console = json.RootElement.GetProperty("Serilog").GetProperty("WriteTo")[0];
        Assert.Equal("Console", console.GetProperty("Name").GetString());
        Assert.Equal(FastTransferLogSettings.ConsoleTemplate, console.GetProperty("Args").GetProperty("outputTemplate").GetString());
    }

    [Fact]
    public void Bulk_batch_size_goes_in_the_target_connection_string()
    {
        var request = new FastTransferRequest
        {
            Point = Point(@"D:\Backups\Sales\s1.bak"),
            SourceSchema = "dbo", SourceTable = "Orders",
            TargetServer = @"localhost\SS2025", TargetDatabase = "Sales", TargetSchema = "dbo", TargetTable = "Orders_r",
            LicensePath = @"C:\FT\FastTransfer.lic",
        };

        // Default: the discrete options, as before.
        foreach (int? size in new int?[] { null, BulkBatch.Default })
        {
            request.BulkBatchSize = size;
            var defaults = FastTransferCommand.Arguments(request).ToList();
            Assert.Contains("--targettrusted", defaults);
            Assert.DoesNotContain("--targetconnectstring", defaults);
        }

        request.BulkBatchSize = 250_000;
        var args = FastTransferCommand.Arguments(request).ToList();
        Assert.DoesNotContain("--targetserver", args);
        Assert.DoesNotContain("--targettrusted", args);
        Assert.Equal(
            @"adbc.arpemssql.server=localhost\SS2025;adbc.arpemssql.database=Sales;adbc.arpemssql.trusted=true;adbc.arpemssql.encrypt=true;adbc.arpemssql.trust_server_cert=true;adbc.arpemssql.app_name=FastRestore;arpemssql.bulk_batch_size=250000",
            args[args.IndexOf("--targetconnectstring") + 1]);
        Assert.Equal("dbo", args[args.IndexOf("--targetschema") + 1]);
        Assert.Equal("Sales", args[args.IndexOf("--targetdatabase") + 1]);
    }

    [Theory]
    [InlineData("srv01,1433", "adbc.arpemssql.server=srv01;adbc.arpemssql.port=1433;")]
    [InlineData("srv01:14330", "adbc.arpemssql.server=srv01;adbc.arpemssql.port=14330;")]
    [InlineData("srv01", "adbc.arpemssql.server=srv01;adbc.arpemssql.database=")]
    public void Target_server_forms(string server, string expectedStart) =>
        Assert.StartsWith(expectedStart, AdbcMssqlTarget.ConnectString(server, "db", 5));

    [Fact]
    public void A_database_name_with_a_semicolon_is_quoted() =>
        Assert.Contains("adbc.arpemssql.database=\"a;b\";", AdbcMssqlTarget.ConnectString("srv", "a;b", 5));

    [Theory]
    [InlineData("500000", 500_000)]
    [InlineData("1 000 000", 1_000_000)]
    [InlineData("1,048,576", 1_048_576)]
    public void Batch_sizes(string text, int expected) => Assert.Equal(expected, BulkBatch.Parse(text, out _));

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("100000001")]
    [InlineData("abc")]
    [InlineData("")]
    public void Bad_batch_sizes(string text)
    {
        Assert.Null(BulkBatch.Parse(text, out string? problem));
        Assert.NotNull(problem);
    }

    [Fact]
    public void FastTransfer_refuses_a_file_name_with_a_semicolon()
    {
        var request = new FastTransferRequest { Point = Point(@"D:\b\a;b.bak"), SourceSchema = "dbo", SourceTable = "t", TargetTable = "t2" };
        Assert.Throws<ArgumentException>(() => FastTransferCommand.Arguments(request));
    }

    [Fact]
    public void Installation_checks()
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\FT\FastTransfer.exe",
            @"C:\FT\runtimes\win-x64\native\arpemsbackup_adbc_driver.dll",
        };
        Version? version = new Version(1, 1, 0, 0);
        FastTransferInstallation Inspect(string? lic = null) => FastTransferInstallation.Inspect(@"C:\FT\FastTransfer.exe", lic, files.Contains, _ => version);

        Assert.Contains("license", Inspect().Problem);

        files.Add(@"C:\FT\FastTransfer.lic");
        FastTransferInstallation ok = Inspect();
        Assert.True(ok.IsUsable, ok.Problem);
        Assert.Equal(@"C:\FT\runtimes\win-x64\native\arpemsbackup_adbc_driver.dll", ok.DriverPath);
        Assert.Equal(@"C:\FT\FastTransfer.lic", ok.LicensePath);

        version = new Version(1, 0, 0, 0);
        Assert.Contains("1.1.0", Inspect().Problem);

        Assert.False(FastTransferInstallation.Inspect(null, null, files.Contains, _ => version).IsUsable);
        Assert.False(FastTransferInstallation.Inspect("FastTransfer.exe", null, files.Contains, _ => version).IsUsable);
    }

    [Fact]
    public void Trust()
    {
        Assert.NotNull(FastTransferTrust.Check(false, null, allowUnsigned: false));
        Assert.Null(FastTransferTrust.Check(false, null, allowUnsigned: true));

        // The subject of the certificate of the FastTransfer 1.1.0-rc0 release.
        const string release = "OID.1.3.6.1.4.1.311.60.2.1.3=FR, OID.1.3.6.1.4.1.311.60.2.1.2=Auvergne-Rhône-Alpes, OID.1.3.6.1.4.1.311.60.2.1.1=Lyon, " +
                               "OID.2.5.4.15=Private Organization, CN=Architecture & Performance, SERIALNUMBER=815 262 803, O=Architecture & Performance, " +
                               "L=Lyon, S=Auvergne-Rhône-Alpes, C=FR";
        Assert.Null(FastTransferTrust.Check(true, release, allowUnsigned: false));
        Assert.Null(FastTransferTrust.Check(true, "CN=\"Architecture & Performance\", O=\"Architecture & Performance\"", allowUnsigned: false));

        // Signed by someone else: refused, even with unsigned builds allowed.
        Assert.NotNull(FastTransferTrust.Check(true, "CN=Someone Else", allowUnsigned: true));
        Assert.NotNull(FastTransferTrust.Check(true, null, allowUnsigned: false));
        // The organization itself, not a name that contains it.
        Assert.NotNull(FastTransferTrust.Check(true, "CN=Architecture & Performance, O=Not Architecture & Performance", allowUnsigned: false));
        Assert.NotNull(FastTransferTrust.Check(true, "CN=x, O=\"Evil, O=Architecture & Performance\"", allowUnsigned: false));
        Assert.NotNull(FastTransferTrust.Check(true, "CN=Architecture & Performance", allowUnsigned: false));
    }

    [Fact]
    public void An_empty_suffix_never_targets_the_source_table()
    {
        Assert.Null(RestoreNaming.CheckSuffix("", allowEmpty: true));
        Assert.NotNull(RestoreNaming.CheckSuffix("", allowEmpty: false));

        // Same database: only another schema (or name) makes it usable.
        Assert.True(RestoreNaming.IsSourceTable(sameDatabase: true, "Sales", "Orders", "sales", "ORDERS"));
        Assert.False(RestoreNaming.IsSourceTable(sameDatabase: true, "Sales", "Orders", "archive", "Orders"));
        Assert.False(RestoreNaming.IsSourceTable(sameDatabase: true, "Sales", "Orders", "Sales", "Orders_restore_20261120"));
        // Another database (or instance): always usable.
        Assert.False(RestoreNaming.IsSourceTable(sameDatabase: false, "Sales", "Orders", "Sales", "Orders"));
    }

    [Fact]
    public void Driver_inside_a_single_file_release()
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\FT\FastTransfer.exe", @"C:\FT\FastTransfer.lic" };
        var version = new Version(1, 1, 0, 0);

        FastTransferInstallation release = FastTransferInstallation.Inspect(@"C:\FT\FastTransfer.exe", null, files.Contains, _ => version,
            (exe, file) => exe == @"C:\FT\FastTransfer.exe" ? $@"C:\cache\id\{file}" : null);
        Assert.True(release.IsUsable, release.Problem);
        Assert.Equal(@"C:\cache\id\arpemsbackup_adbc_driver.dll", release.DriverPath);

        Assert.Contains("not found in or next to", FastTransferInstallation.Inspect(@"C:\FT\FastTransfer.exe", null, files.Contains, _ => version, (_, _) => null).Problem);
        Assert.Contains("could not be taken out", FastTransferInstallation.Inspect(@"C:\FT\FastTransfer.exe", null, files.Contains, _ => version,
            (_, _) => throw new IOException("disk full")).Problem);
    }

    [Fact]
    public void Non_persisted_computed_columns_come_back_at_their_place()
    {
        var backup = new[]
        {
            new BackupColumn("Id", "int", false),
            new BackupColumn("Node", "hierarchyid", true),
            new BackupColumn("Total", "money", true),     // persisted computed: stored, back with its values
            new BackupColumn("Name", "nvarchar(50)", false),
        };
        var live = new[]
        {
            new LiveColumn("Id", false, false, null),
            new LiveColumn("Node", false, false, null),
            new LiveColumn("Level", true, false, "([Node].[GetLevel]())"),
            new LiveColumn("Total", true, true, "([Id]*(2))"),
            new LiveColumn("Name", false, false, null),
            new LiveColumn("Upper", true, false, "(upper([Name]))"),
            new LiveColumn("Added", false, false, null),   // added after the backup: not recreated
        };

        var merged = ComputedColumns.Merge(backup, live);
        Assert.Equal(new[] { "Id", "Node", "Level", "Total", "Name", "Upper" }, merged.Select(c => c.Name));
        Assert.True(merged[2].IsComputed);
        Assert.False(merged[3].IsComputed);
        Assert.Equal(4, ComputedColumns.StoredOnly(merged).Count);

        string sql = TableDdl.CreateHeap("dbo", "t", merged, "x");
        Assert.Contains("[Level] AS ([Node].[GetLevel]()),", sql);
        Assert.Contains("[Upper] AS (upper([Name]))", sql);
        Assert.Contains("[Total] money NULL,", sql);
    }

    [Fact]
    public void A_computed_column_first_in_the_live_table_goes_first()
    {
        var merged = ComputedColumns.Merge(
            new[] { new BackupColumn("A", "int", false) },
            new[] { new LiveColumn("C", true, false, "((1))"), new LiveColumn("A", false, false, null) });
        Assert.Equal(new[] { "C", "A" }, merged.Select(c => c.Name));
    }

    [Theory]
    [InlineData(@"localhost\SS2025", @"localhost\SS2025")]
    [InlineData(@".\SS2025", @"localhost\SS2025")]
    [InlineData(@"(local)", "localhost")]
    [InlineData("tcp:srv01,1433", "srv01,1433")]
    [InlineData("srv01.corp.local", "srv01.corp.local")]
    public void Server_names_for_FastTransfer(string ssms, string expected) => Assert.Equal(expected, ServerNames.ForFastTransfer(ssms));

    [Fact]
    public void Engine_json_round_trip()
    {
        var result = new SchemaResult
        {
            Ok = true,
            Columns = new[] { new SchemaColumn { Name = "Id", Type = "int", Nullable = false } },
            BackupFinishDate = "2026-11-20T01:00:00",
        };
        SchemaResult back = SchemaResult.FromJson(result.ToJson());
        Assert.True(back.Ok);
        Assert.Equal("int", back.Columns!.Single().Type);
        Assert.Equal("2026-11-20T01:00:00", back.BackupFinishDate);
        Assert.Contains("\"v\":1", result.ToJson());
    }
}
