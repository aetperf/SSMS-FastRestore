using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using FastRestore.Core;
using FastRestore.Core.Restore;
using FastRestore.UI;
using FastRestore.Vsix;

namespace FastRestore.UI.Smoke;

/// <summary>
/// <c>FastRestore.UI.Live.exe &lt;output&gt; &lt;theme&gt; &lt;server&gt; &lt;database&gt; &lt;FastTransfer.exe&gt; &lt;license&gt; [suffix]</c>:
/// restores real tables through the extension's backend and saves a PNG of each step; <c>result-live.txt</c> lists the
/// checks that failed, <c>restored.txt</c> the tables created.
/// </summary>
internal static partial class Program
{
    /// <summary>The suffix of the restored tables; another one (the screenshots of the README) as the 7th argument.</summary>
    private static string Suffix = "_live_{yyyyMMdd}";

    private static string _server = @"localhost\SS2025";
    private static string _database = "AdventureWorks2025";
    private static OptionsPage _options = new();
    private static OutputLog _log = null!;
    private static readonly List<string> Restored = new();

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--demo") return Demo(args.Skip(1).ToArray());
        if (args.Length > 0 && args[0] == "--shrink") return Shrink(args.Skip(1).ToArray());

        _output = args[0];
        _theme = args[1];
        _server = args[2];
        _database = args[3];
        if (args.Length > 6 && args[6].Length > 0) Suffix = args[6];
        _options = new OptionsPage
        {
            FastTransferPath = args[4],
            LicensePath = args[5],
            AllowUnsignedFastTransfer = true,
        };
        Directory.CreateDirectory(_output);
        _log = new OutputLog(Path.Combine(_output, "output-pane.txt"));

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Palette(app.Resources, _theme);
        app.DispatcherUnhandledException += (_, e) =>
        {
            Failures.Add("Unhandled on the UI thread: " + e.Exception);
            e.Handled = true;
        };
        app.Startup += async (_, _) =>
        {
            try
            {
                // FASTRESTORE_LIVE_FILES=a.bak;b.bak...: the Databases folder only, with these backup files
                if (Environment.GetEnvironmentVariable("FASTRESTORE_LIVE_FILES") is string files && files.Length > 0)
                {
                    await FilesLive(files.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries));
                }
                // FASTRESTORE_LIVE_LOGS=<target database>: "Apply log backups" only, on a database with log backups (LogsLive.cs)
                else if (Environment.GetEnvironmentVariable("FASTRESTORE_LIVE_LOGS") is string logsTarget && logsTarget.Length > 0)
                {
                    await LogsLive(logsTarget);
                }
                else
                {
                    await DatabaseLive();
                    await TableLive();
                }
            }
            catch (Exception ex)
            {
                Failures.Add(ex.ToString());
            }
            finally
            {
                File.WriteAllText(Path.Combine(_output, "restored.txt"), string.Join(Environment.NewLine, Restored));
                File.WriteAllText(Path.Combine(_output, "result-live.txt"), Failures.Count == 0 ? "OK" : string.Join(Environment.NewLine + Environment.NewLine, Failures));
                app.Shutdown(Failures.Count == 0 ? 0 : 1);
            }
        };
        return app.Run();
    }

    /// <summary>The connection an Object Explorer node gives: Windows authentication on the instance.</summary>
    private static RestoreBackend Backend(ObjectExplorerNode node)
    {
        NodeConnection connection = NodeConnection.FromSqlConnectionInfo(new
        {
            ConnectionString = $"Data Source={_server};Integrated Security=True;Encrypt=True;Trust Server Certificate=True",
            ServerName = _server,
            UseIntegratedSecurity = true,
            UserName = (string?)null,
            Authentication = "ActiveDirectoryIntegrated",
        })!;
        var backend = new RestoreBackend(node, connection, _options, null!, _log, "(live test, outside SSMS)");
        _log.Write($"FastTransfer {backend.FastTransfer?.Executable} {backend.FastTransfer?.Version}; driver {backend.FastTransfer?.DriverPath}");
        Check(backend.SetupProblem is null, "no setup problem: " + backend.SetupProblem);
        return backend;
    }

    private static async Task DatabaseLive()
    {
        var node = ObjectExplorerNode.FromNavigationContext($"Server[@Name='{_server}']/Database[@Name='{_database}']");
        var model = new DatabaseRestoreViewModel(Backend(node), node);
        var window = new DatabaseRestoreWindow(model);
        model.ConfirmOverwrite = tables => { _log.Write("Confirmed the overwrite of " + string.Join(", ", tables)); return true; };
        Show(window);

        await Until(() => !model.IsBusy && model.Picker.SelectedPoint is not null, "a restore point is selected", 60);
        await Snapshot(window, "live-1-point");

        model.NextCommand.Execute(null);
        await Until(() => !model.IsBusy && (model.Tables.Count > 0 || model.Error is not null), "the tables of the backup are listed", 600);
        Check(model.Error is null, "the tables are listed with the driver bundled with FastTransfer: " + model.Error);
        Check(model.TablesWarning is null, "table statistics are there (catalog of the 0.4.0 driver): " + model.TablesWarning);

        // SalesOrderHeader: an all-NULL nvarchar column (Comment), loaded since ArpeMSSQL 0.8.3 (aetperf/ArpeMSSQL#270).
        string[] picks = { "Sales.SalesOrderDetail", "Sales.SalesOrderHeader", "Sales.Customer", "Production.Product", "HumanResources.Employee", "Person.Person" };
        foreach (TableItem table in model.Tables.Where(t => picks.Contains(t.FullName))) table.IsPicked = true;
        Check(model.PickedCount == picks.Length, $"{picks.Length} tables picked");
        model.SelectedTable = model.Tables.First(t => t.FullName == "Sales.SalesOrderDetail");
        await Snapshot(window, "live-2-tables");

        model.RestoreCommand.Execute(null);
        await Until(() => model.Step == DatabaseStep.Targets && !model.IsBusy && model.Targets.All(t => t.TargetName.Length > 0), "the target names are checked", 60);
        model.Suffix = Suffix;
        await Until(() => !model.IsBusy && model.Targets.All(t => t.TargetName.Contains(Suffix.Split('{')[0])), "the names follow the suffix", 60);
        await Task.Delay(500);
        if (model.Targets.Any(t => t.CanOverwrite && !t.Overwrite)) model.ToggleOverwriteAllCommand.Execute(null);

        TargetItem detail = model.Targets.Single(t => t.Name == "SalesOrderDetail");
        detail.Compression = "PAGE";
        detail.BatchSizeText = "50 000";
        model.Targets.Single(t => t.Name == "Customer").Compression = "Columnstore";
        model.Targets.Single(t => t.Name == "Person").Compression = "Columnstore"; // xml columns: PAGE instead, with a note
        await Task.Delay(300);
        Check(model.CanGoNext, "ready to restore: " + model.TargetsSummary);
        await Snapshot(window, "live-3-targets");

        model.NextCommand.Execute(null);
        await Task.Delay(1500);
        await Snapshot(window, "live-4-running");
        await Until(() => model.Finished, "the restore ends", 900);
        foreach (RunItem run in model.Runs)
        {
            Restored.Add($"{model.Runs.Count}|{run.Target.Schema}|{run.Target.Name}|{run.Target.TargetDatabase}|{run.Target.TargetSchema}|{run.Target.TargetName}|{run.State}|{run.Status}");
            Check(run.State == RunState.Done, $"{run.Title}: {run.State} {run.Status}");
        }

        RunItem detailRun = model.Runs.Single(r => r.Target.Name == "SalesOrderDetail");
        Check(detailRun.Log.Contains("arpemssql.bulk_batch_size=50000"), "SalesOrderDetail loaded with batches of 50,000 rows");
        Check(!model.Runs.Single(r => r.Target.Name == "Product").Log.Contains("bulk_batch_size"), "Product keeps the default batch size (no target connection string)");
        File.WriteAllText(Path.Combine(_output, "log-SalesOrderDetail.txt"), detailRun.Log);
        detailRun.IsLogOpen = true;
        await Task.Delay(400);
        TextBox detailLog = Find<TextBox>(window, t => t.IsVisible && t.Text.Contains("Provided Run ID"));
        Check(detailLog.VerticalOffset > 0 && LogTail.IsAtTail(detailLog), "the log of SalesOrderDetail opens on its tail");
        await Snapshot(window, "live-5-done");
        window.Close();
    }

    /// <summary>
    /// The Databases folder: backup files picked (read by the driver bundled with FastTransfer, 0.7.0+), the latest point
    /// of their database, two of its tables restored with the suffix into the database of the same name.
    /// </summary>
    private static async Task FilesLive(string[] files)
    {
        var node = ObjectExplorerNode.FromNavigationContext($"Server[@Name='{_server}']/DatabasesFolder");
        RestoreBackend backend = Backend(node);
        var model = new DatabaseRestoreViewModel(backend, node);
        var window = new DatabaseRestoreWindow(model);
        model.PickFiles = () => files;
        model.ConfirmOverwrite = tables => { _log.Write("Confirmed the overwrite of " + string.Join(", ", tables)); return true; };
        Show(window);

        await Until(() => model.Step == DatabaseStep.BackupFiles, "the backup files step", 30);
        model.AddFilesCommand.Execute(null);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        model.NextCommand.Execute(null);
        await Until(() => !model.IsBusy && (model.BackupDatabases.Count > 0 || model.Error is not null), "the files are read", 900);
        _log.Write($"Files read in {watch.Elapsed.TotalSeconds:0.0} s; databases {string.Join(", ", model.BackupDatabases)}; problems {model.FilesProblems ?? "none"}");
        Check(model.Error is null, "the files are read: " + model.Error);
        await Snapshot(window, "files-1-read");
        // one database: Read the files goes on to its restore points; several: choose one, then Next
        if (model.Step == DatabaseStep.BackupFiles)
        {
            if (model.SelectedBackupDatabase is null && model.BackupDatabases.Count > 0) model.SelectedBackupDatabase = model.BackupDatabases[0];
            model.NextCommand.Execute(null);
        }

        await Until(() => model.Step == DatabaseStep.RestorePoint && model.Picker.SelectedPoint is not null, "a restore point of the files", 60);
        FastRestore.Core.Backups.RestorePoint point = model.Picker.SelectedPoint!.Point;
        _log.Write($"Point {point.Kind} {point.FinishDate:yyyy-MM-dd HH:mm:ss}, restorable {point.IsRestorable}: {string.Join(", ", point.Files)}");
        Check(point.IsRestorable, "the latest point is restorable: " + point.Describe());
        await Snapshot(window, "files-2-point");

        model.NextCommand.Execute(null);
        await Until(() => !model.IsBusy && (model.Tables.Count > 0 || model.Error is not null), "the tables of the files are listed", 900);
        Check(model.Error is null, "the tables are listed: " + model.Error);
        string[] picks = { "dbo.region", "dbo.nation" };
        foreach (TableItem table in model.Tables.Where(t => picks.Contains(t.FullName))) table.IsPicked = true;
        Check(model.PickedCount == picks.Length, $"{picks.Length} tables picked of {model.Tables.Count}");
        await Snapshot(window, "files-3-tables");

        model.RestoreCommand.Execute(null);
        await Until(() => model.Step == DatabaseStep.Targets && !model.IsBusy && !model.Target.IsLoading && model.Targets.All(t => t.TargetName.Length > 0), "the target names are checked", 60);
        _log.Write($"Target {model.Target.Target?.Server} / {model.Target.Target?.Database}");
        model.Suffix = "_files_live";
        await Until(() => !model.IsBusy && model.Targets.All(t => t.TargetName.EndsWith("_files_live")), "the names follow the suffix", 60);
        await Task.Delay(500);
        if (model.Targets.Any(t => t.CanOverwrite && !t.Overwrite)) model.ToggleOverwriteAllCommand.Execute(null);
        await Task.Delay(300);
        Check(model.CanGoNext, "ready to restore: " + model.TargetsSummary);
        await Snapshot(window, "files-4-targets");

        model.NextCommand.Execute(null);
        await Until(() => model.Finished, "the restore ends", 900);
        foreach (RunItem run in model.Runs)
        {
            Restored.Add($"{run.Target.Schema}|{run.Target.Name}|{run.Target.TargetDatabase}|{run.Target.TargetSchema}|{run.Target.TargetName}|{run.State}|{run.Status}");
            Check(run.State == RunState.Done, $"{run.Title}: {run.State} {run.Status}");
        }

        await Snapshot(window, "files-5-done");
        window.Close();
    }

    /// <summary>One table: Production.Product, restored again just above, so Overwrite (confirmed), batches of 100 rows.</summary>
    private static async Task TableLive()
    {
        var node = ObjectExplorerNode.FromNavigationContext($"Server[@Name='{_server}']/Database[@Name='{_database}']/Table[@Name='Product' and @Schema='Production']");
        var model = new RestoreWizardViewModel(Backend(node), node);
        var window = new RestoreWizardWindow(model);
        int confirmations = 0;
        model.ConfirmOverwrite = tables => { confirmations++; _log.Write("Confirmed the overwrite of " + string.Join(", ", tables)); return true; };
        Show(window);

        await Until(() => !model.IsBusy && model.SelectedPoint is not null, "a restore point is selected (table)", 60);
        await Snapshot(window, "live-6-table-point");
        model.NextCommand.Execute(null);
        await Until(() => model.Step == WizardStep.Target && !model.IsBusy, "the target step", 600);
        model.Suffix = Suffix;
        await Until(() => model.CanOverwrite || model.NameIsFree, "the name is checked", 60);
        Check(model.CanOverwrite, "the table restored just before can be overwritten");
        model.Overwrite = true;
        model.BatchSizeText = "100";
        await Task.Delay(300);
        await Snapshot(window, "live-7-table-target");

        model.NextCommand.Execute(null);
        await Until(() => model.Step == WizardStep.Summary && model.Ddl is not null, "the summary is ready", 120);
        await Snapshot(window, "live-8-table-summary");
        model.NextCommand.Execute(null);
        await Until(() => model.Finished, "the table restore ends", 600);
        Check(confirmations == 1, "the overwrite was confirmed once");
        Check(model.Error is null, "the table restore succeeded: " + model.Error);
        await Task.Delay(400);
        var tableLog = (TextBox)window.FindName("LogBox");
        Check(tableLog.VerticalOffset > 0 && LogTail.IsAtTail(tableLog), "the log of the table restore shows its tail");
        await Snapshot(window, "live-9-table-done");
        window.Close();
    }
}
