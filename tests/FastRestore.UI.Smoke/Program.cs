using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FastRestore.Core;
using FastRestore.Core.Backups;
using FastRestore.Core.Restore;
using FastRestore.Core.Sql;
using FastRestore.UI;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Task = System.Threading.Tasks.Task; // the SDK 15 (SSMS 20 build) also has Microsoft.VisualStudio.Shell.Task

namespace FastRestore.UI.Smoke;

/// <summary>
/// <c>FastRestore.UI.Smoke.exe &lt;output directory&gt; light|dark</c>: walks both wizards with <see cref="FakeBackend"/>,
/// saves a PNG of each step, writes <c>result.txt</c>, exits 0 when nothing failed.
/// </summary>
internal static partial class Program
{

    [STAThread]
    private static int Main(string[] args)
    {
        _output = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "FastRestore.Smoke");
        _theme = args.Length > 1 ? args[1] : "light";
        Directory.CreateDirectory(_output);

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        BusyViewModel.ProgressDelay = TimeSpan.FromSeconds(1);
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
                // A third argument runs one scenario only (a change to one screen is checked on that screen).
                string only = args.Length > 2 ? args[2] : string.Empty;
                if (only is "" or "driver") await DriverScenario();
                if (only is "" or "database") await DatabaseScenario();
                if (only is "" or "logs") await LogsScenario();
                if (only is "" or "table") await TableScenario();
                if (only is "" or "files") await FilesScenario();
            }
            catch (Exception ex)
            {
                Failures.Add(ex.ToString());
            }
            finally
            {
                File.WriteAllText(Path.Combine(_output, $"result-{_theme}.txt"), Failures.Count == 0 ? "OK" : string.Join(Environment.NewLine + Environment.NewLine, Failures));
                app.Shutdown(Failures.Count == 0 ? 0 : 1);
            }
        };
        return app.Run();
    }

    /// <summary>"Apply log backups" on the screen of the calendar: the log backups on the time line, the end of one chosen.</summary>
    private static async Task LogsScenario()
    {
        var node = ObjectExplorerNode.FromNavigationContext(@"Server[@Name='localhost\SS2025']/Database[@Name='SalesDb']");
        var model = new DatabaseRestoreViewModel(new FakeBackend(), node);
        var window = new DatabaseRestoreWindow(model);
        Show(window);
        RestorePointPickerViewModel picker = model.Picker;

        await Until(() => !model.IsBusy && picker.SelectedPoint is not null, "a restore point is selected");
        Check(picker.CanApplyLogs && !picker.ApplyLogs, "log backups can be applied, and are not unless asked");
        Check(picker.TimelinePoints.Count > 0 && picker.TimelinePoints.All(p => p.Point.Kind != RestorePointKind.Log), "the time line shows the backups of the day, without log backups");
        DateTime differentialDay = picker.SelectedDate!.Value;

        picker.ApplyLogs = true;
        await Until(() => !model.IsBusy && picker.Days.Count == 4, "the log backups are read: today has points too");
        Check(picker.SelectedDate == differentialDay, "the day chosen is kept");
        Check(picker.TimelinePoints.Any(p => p.Point.Kind == RestorePointKind.Log), "the log backups of the day are on the time line");
        Check(picker.Days[DateTime.Today].Mark == DayMark.Log, "a day whose latest point is a log backup has its own mark");
        Check(picker.PointsSummary.Contains("log"), "the summary counts the log backups: " + picker.PointsSummary);
        await Snapshot(window, "logs-1-day");

        // The chain: a log backup after a differential is applied to it; after a lost log backup, nothing until the next differential.
        picker.SelectedDate = DateTime.Today.AddDays(-2);
        List<PointItem> day = picker.TimelinePoints.ToList();
        PointItem afterDiff = day.First(p => p.Point.Kind == RestorePointKind.Log && p.Point.FinishDate.Hour == 3 && p.Point.FinishDate.Minute == 0);
        Check(afterDiff.IsRestorable && afterDiff.Point.Base?.Kind == RestorePointKind.Differential && afterDiff.Point.LogCount == 2, "02:30 and 03:00 are applied to the differential of 02:00: " + afterDiff.Status);
        Check(afterDiff.Point.Files.Count == 4 && afterDiff.Point.Files[0].EndsWith("FULL.bak") && afterDiff.Point.Files[3].EndsWith("0300.trn"), "full, differential, then the log backups in order: " + afterDiff.Files);
        PointItem lost = day.First(p => p.Point.FinishDate.Hour == 17 && p.Point.FinishDate.Minute == 0);
        PointItem afterLost = day.First(p => p.Point.FinishDate.Hour == 18 && p.Point.FinishDate.Minute == 0);
        Check(!lost.IsRestorable && lost.Point.Reason == NotRestorableReason.FileMissing, "the lost log backup says its file is missing: " + lost.Status);
        Check(!afterLost.IsRestorable && afterLost.Point.Reason == NotRestorableReason.LogBackupNotRestorable, "the log backups after it cannot be applied: " + afterLost.Status);

        picker.SelectedPoint = afterLost;
        Check(picker.SelectedPoint != afterLost, "a log backup that cannot be applied cannot be chosen");
        picker.SelectedPoint = afterDiff;
        Check(picker.SelectedPoint == afterDiff && model.NextCommand.CanExecute(null), "the end of a log backup is chosen");
        await Snapshot(window, "logs-2-chosen");

        // Its restore: the files by their full paths, restore_log=true.
        var request = new FastRestore.Core.FastTransfer.FastTransferRequest
        {
            Point = afterDiff.Point, SourceSchema = "dbo", SourceTable = "Orders", TargetServer = "srv", TargetDatabase = "db", TargetSchema = "dbo", TargetTable = "Orders_r", LicensePath = @"C:\ft.lic",
        };
        string command = string.Join(" ", FastRestore.Core.FastTransfer.FastTransferCommand.Arguments(request));
        Check(command.Contains("adbc.arpemsbackup.restore_log=true") && command.Contains(@"D:\Backups\LOG\SalesDb_LOG_") && !command.Contains("--sourceserver"), "FastTransfer is asked to apply the log backups: " + command);

        // What the driver refuses as of the end of a log backup is said in FastRestore's terms too.
        const string open = "[ArpeMSBackup] catalog of D:\\b\\full.bak;D:\\b\\l1.trn: page (1:20) holds rows changed by a transaction that is still open where the log read ends (transaction 0000:00000553)";
        Check(LogSupport.Hint(open, afterDiff.Point).Contains("choose a later log backup"), "a transaction still open at the end of the log: what to do is said");
        Check(LogSupport.Hint("file not found", afterDiff.Point).Length == 0 && LogSupport.Hint(open, day.First(p => p.Point.Kind != RestorePointKind.Log).Point).Length == 0, "no hint for another error, nor for a full or differential point");

        picker.ApplyLogs = false;
        await Until(() => !model.IsBusy && picker.Days.Count == 3, "without the option, the log backups are gone");
        Check(picker.SelectedPoint is not null && picker.SelectedPoint.Point.Kind != RestorePointKind.Log, "a full or differential point is chosen again");
        window.Close();

        // A FastTransfer too old to know the option: the box cannot be ticked, and says why.
        var old = new DatabaseRestoreViewModel(new FakeBackend(), node);
        old.Picker.SetLogSupport(false, LogSupport.Note);
        old.Picker.ApplyLogs = true;
        Check(!old.Picker.ApplyLogs && old.Picker.ApplyLogsNote is not null, "an older FastTransfer: log backups cannot be applied");
    }

    private static async Task DatabaseScenario()
    {
        var node = ObjectExplorerNode.FromNavigationContext(@"Server[@Name='localhost\SS2025']/Database[@Name='SalesDb']");
        var backend = new FakeBackend();
        var model = new DatabaseRestoreViewModel(backend, node);
        var window = new DatabaseRestoreWindow(model);
        int confirmations = 0;
        bool answer = true;
        model.ConfirmOverwrite = _ => { confirmations++; return answer; };
        Show(window);

        await Until(() => !model.IsBusy && model.Picker.SelectedPoint is not null, "a restore point is selected");
        Check(model.Picker.Days.Count == 3, "three days of backups");
        await Snapshot(window, "db-1-point");

        // First read: the backup is indexed; the progress bar and Cancel show after the delay. Cancel goes back.
        model.NextCommand.Execute(null);
        await Until(() => model.Busy.ShowProgress && model.Busy.Percent > 20, "the indexing progress shows");
        Check(!model.Busy.IsIndeterminate && (model.Busy.Detail ?? string.Empty).Contains("Indexing"), "the indexing progress is determinate and described");
        await Until(() => (model.Busy.Detail ?? string.Empty).Contains("GB/s"), "the reading speed shows");
        await Snapshot(window, "db-1b-indexing");
        model.Busy.CancelCommand.Execute(null);
        await Until(() => !model.IsBusy, "the cancel ends the read");
        Check(model.Step == DatabaseStep.RestorePoint && model.Tables.Count == 0 && model.Error is not null, "a cancelled read goes back to the restore point");

        // Read again: this time it completes.
        model.NextCommand.Execute(null);
        await Until(() => !model.IsBusy && model.Tables.Count > 0, "the tables of the backup are listed", 20);
        Check(model.Step == DatabaseStep.Tables, "Tables step");
        Check(model.DatabaseFiles.Count == 3, "three database files");

        // The backup and database files: folded at first, ☰ unfolds them; the size is the full's plus the diff's.
        ToggleButton filesToggle = (ToggleButton)window.FindName("FilesToggle");
        Check(!model.ShowFiles && filesToggle.IsChecked == false, "the files panel is folded when the window opens");
        Check(model.BackupFiles.Count == 2 && model.BackupFiles[0].Kind == "full" && model.BackupFiles[1].Kind == "differential", "the full then the diff in the backup files");
        Check(model.BackupFiles[0].Size.Length > 0 && model.BackupFiles[1].Size.Length > 0, "the size of each backup file");
        Check(model.BackupSize.Contains("(full) + ") && model.BackupSize.EndsWith("(diff)"), "backup size: full + diff: " + model.BackupSize);
        filesToggle.IsChecked = true;
        await Task.Delay(100);
        Check(model.ShowFiles, "☰ unfolds the files panel");
        await Snapshot(window, "db-2b-files");

        // A backup striped over 16 files and a database of 20 files: the panel stops at 30 % of the step's height and
        // scrolls, the tables keep their room.
        var shownBackupFiles = model.BackupFiles.ToList();
        var shownDatabaseFiles = model.DatabaseFiles.ToList();
        model.BackupFiles.Clear();
        for (int i = 1; i <= 16; i++) model.BackupFiles.Add(new BackupFileItem($@"\\backup01\sql\SalesDb\SalesDb_FULL_{i:00}_of_16.bak", "full", 3_450_000_000));
        for (int i = 1; i <= 19; i++)
            model.DatabaseFiles.Add(new DatabaseFileItem(new DatabaseFileRecord { LogicalName = $"SalesDb_Data{i:00}", PhysicalName = $@"F:\Data\SalesDb_Data{i:00}.ndf", FileType = 'D', FileGroup = "DATA", FileSize = 16L << 30, BackupSize = 9L << 30 }));
        await Task.Delay(200);
        FrameworkElement tablesStep = (FrameworkElement)window.FindName("TablesStep");
        ScrollViewer filesScroll = (ScrollViewer)window.FindName("FilesScroll");
        Check(filesScroll.ActualHeight <= tablesStep.ActualHeight * 0.3 + 1, $"the files panel stops at 30 % of the step ({filesScroll.ActualHeight:0} of {tablesStep.ActualHeight:0})");
        Check(filesScroll.ExtentHeight > filesScroll.ViewportHeight && filesScroll.ComputedVerticalScrollBarVisibility == Visibility.Visible, "the files panel scrolls when its files exceed it");
        DataGrid tablesGrid = Find<DataGrid>(window, g => g.IsVisible && ReferenceEquals(g.ItemsSource, model.TablesView));
        Check(tablesGrid.ActualHeight >= 120, $"the tables keep their room ({tablesGrid.ActualHeight:0})");
        await Snapshot(window, "db-2c-many-files");
        model.BackupFiles.Clear();
        model.DatabaseFiles.Clear();
        foreach (BackupFileItem file in shownBackupFiles) model.BackupFiles.Add(file);
        foreach (DatabaseFileItem file in shownDatabaseFiles) model.DatabaseFiles.Add(file);
        filesToggle.IsChecked = false;

        // "Restore to Database..." is off and grey until a table is picked, then on and blue.
        await Task.Delay(100);
        Button restore = Find<Button>(window, b => (b.Content as string) == "Restore to Database...");
        Check(!restore.IsEnabled, "Restore to Database is off with no table picked");
        await Snapshot(window, "db-2a-nothing-picked");
        model.Tables.First(t => t.Name == "PriceLists").IsPicked = true;
        await Task.Delay(100);
        Check(restore.IsEnabled, "Restore to Database is on once a table is picked");
        Check(restore.Background is SolidColorBrush blue && blue.Color == ((SolidColorBrush)Application.Current.Resources[Accent.Background]).Color,
            "Restore to Database is blue once a table is picked");
        model.Tables.First(t => t.Name == "PriceLists").IsPicked = false;
        model.SelectedTable = model.Tables.First(t => t.Name == "Orders");
        model.Tables.First(t => t.Name == "Orders").IsPicked = true;
        model.Tables.First(t => t.Name == "OrderLines").IsPicked = true;
        await Snapshot(window, "db-2-tables");

        model.TogglePickAllCommand.Execute(null);
        Check(model.PickedCount == model.Tables.Count(t => t.CanRestore), "the header check box picks every restorable table");
        Check(!model.Tables.First(t => t.Name == "Documents").IsPicked, "a table with a json column cannot be picked");
        model.TogglePickAllCommand.Execute(null);
        Check(model.PickedCount == 0, "a second click unpicks them all");

        model.Search = "Sales.";
        model.SelectVisibleCommand.Execute(null);
        Check(model.PickedCount == 4, "Select visible picks the 4 Sales tables");
        model.Search = string.Empty;

        model.RestoreCommand.Execute(null);
        await Until(() => model.Step == DatabaseStep.Targets && model.Targets.All(t => t.TargetName.Length > 0), "the target names are checked");
        TargetItem orders = model.Targets.Single(t => t.Name == "Orders");
        TargetItem returns = model.Targets.Single(t => t.Name == "Returns");
        Check(orders.State == TargetState.ExistsFromFastRestore && orders.CanOverwrite, "Orders exists from FastRestore: may be overwritten");
        Check(returns.State == TargetState.ExistsOther && !returns.CanOverwrite, "Returns exists, not from FastRestore: blocked");
        Check(!model.CanGoNext, "cannot restore while a name is taken");
        model.ToggleOverwriteAllCommand.Execute(null);
        Check(orders.Overwrite && !returns.Overwrite, "Overwrite all ticks only the FastRestore tables");
        await Snapshot(window, "db-3-targets");

        // Another database: its only schema is dbo; the Sales tables have no schema there until one is chosen.
        model.Target.Database = "SalesDb_copy";
        await Until(() => orders.State == TargetState.SchemaMissing, "a schema missing in the other database is reported");
        Check(!model.CanGoNext, "cannot restore into a missing schema");
        model.DefaultSchema = "dbo";
        model.Suffix = string.Empty;
        await Until(() => model.Targets.All(t => t.TargetSchema == "dbo" && t.State == TargetState.Free), "the default schema applies to every table");
        Check(orders.TargetName == "Orders" && model.SuffixProblem is null && model.CanGoNext, "in another database the suffix may be empty");
        await Snapshot(window, "db-3b-other-database");

        // Another database without ARCHIVE: the filegroups go back to the default one.
        Check(model.DefaultFilegroup == TableStorage.DefaultFilegroup, "a filegroup missing in the other database falls back to the default one");

        // Back to the source database, each table in its own schema, with a new suffix.
        model.Target.Database = "SalesDb";
        model.DefaultSchema = DatabaseRestoreViewModel.KeepSourceSchema;
        model.Suffix = "_restore_{yyyyMMdd_HHmm}";
        await Until(() => model.Targets.All(t => t.TargetSchema == t.Schema) && returns.State == TargetState.Free, "a new suffix frees the names");
        returns.TargetSchema = "archive";
        await Until(() => returns.TargetSchema == "archive" && returns.State == TargetState.Free, "one table goes to another schema");
        Check(model.CanGoNext, "ready to restore");

        // An empty suffix in the source database: allowed for the table in another schema, never onto a source table.
        model.Suffix = string.Empty;
        await Until(() => orders.State == TargetState.SameAsSource, "an empty suffix in the same schema is the source table itself");
        Check(model.SuffixProblem is null && returns.TargetName == "Returns" && returns.State != TargetState.SameAsSource,
            "in another schema of the same database the suffix may be empty");
        Check(orders.Status.Contains("Source table itself") && !model.CanGoNext, "the source table itself blocks the restore");
        await Snapshot(window, "db-3d-empty-suffix");
        model.Suffix = "_restore_{yyyyMMdd_HHmm}";
        await Until(() => model.Targets.All(t => t.State == TargetState.Free), "the suffix is back");

        // Storage: ARCHIVE for all, Columnstore for all; Customers has an xml column: PAGE, with a note.
        await Until(() => model.Target.HasFilegroup("ARCHIVE"), "the filegroups of SalesDb are listed");
        model.DefaultFilegroup = "ARCHIVE";
        model.DefaultCompression = "Columnstore";
        TargetItem customers = model.Targets.Single(t => t.Name == "Customers");
        Check(model.Targets.All(t => t.Filegroup == "ARCHIVE"), "the default filegroup applies to every table");
        Check(orders.Compression == "Columnstore" && customers.Compression == "PAGE" && (customers.CompressionNote ?? string.Empty).Contains("Extra (xml)"),
            "Columnstore where possible, PAGE with a note for the xml table");
        // Batch size: invalid blocks the table; below 102,400 with Columnstore warns; Orders gets 500,000.
        TargetItem orderLines = model.Targets.Single(t => t.Name == "OrderLines");
        orderLines.BatchSizeText = "0";
        Check(!orderLines.IsReady && orderLines.Status.Contains("batch size") && !model.CanGoNext, "an invalid batch size blocks the table");
        orderLines.BatchSizeText = "50 000";
        Check(orderLines.IsReady && orderLines.Status.Contains("delta store"), "a small batch with Columnstore warns about the delta store");
        model.DefaultBatchSize = "1 000 000";
        Check(model.Targets.All(t => t.BatchSize == 1_000_000), "the default batch size applies to every table");
        orders.BatchSizeText = "500000";

        // FastTransfer's degree per table, by default from the size of its data: 1 below 500 MB, -4 up to 10 GB, -3 above.
        Check(customers.DegreeText == "1" && orders.DegreeText == "-4" && orderLines.DegreeText == "-3",
            $"default degrees from the data size: Customers {customers.DegreeText}, Orders {orders.DegreeText}, OrderLines {orderLines.DegreeText}");
        orders.DegreeText = "0";
        Check(!orders.IsReady && orders.Status.Contains("degree") && !model.CanGoNext, "an invalid degree blocks the table");
        orders.DegreeText = "8";
        Check(orders.IsReady && orders.Degree == 8, "a degree typed for one table");
        await Snapshot(window, "db-3c-storage");

        model.ParallelText = "2";
        model.NextCommand.Execute(null);
        await Until(() => model.Finished, "the restores end", 30);
        Check(model.Runs.Count(r => r.State == RunState.Done) == 3, "three tables restored");
        Check(confirmations == 0, "no confirmation without Overwrite");
        lock (backend.Sql)
        {
            Check(backend.Sql.Any(s => s.Contains("CREATE TABLE [Sales].[Orders_restore_") && s.Contains("ON [ARCHIVE]")), "tables created on ARCHIVE");
            Check(backend.Sql.Any(s => s.Contains("CREATE TABLE [Sales].[Customers_restore_") && s.Contains("DATA_COMPRESSION = PAGE")), "the xml table compressed PAGE");
            int create = backend.Sql.FindIndex(s => s.Contains("CREATE TABLE [Sales].[Orders_restore_") && s.Contains("CREATE CLUSTERED COLUMNSTORE INDEX [i0] ON [Sales].[Orders_restore_") && s.Contains("] ON [ARCHIVE];"));
            int load = backend.Sql.FindIndex(s => s.StartsWith("LOAD Orders_restore_"));
            Check(create >= 0 && load > create, "the columnstore index i0 is created with the table, on ARCHIVE, before the load");
            Check(!backend.Sql.Any(s => s.Contains("COLUMNSTORE INDEX [i0] ON [Sales].[Customers_restore_")), "no columnstore index on the xml table");
            Check(backend.Sql.Any(s => s.StartsWith("LOAD Orders_restore_") && s.Contains("--targetconnectstring") && s.Contains("arpemssql.bulk_batch_size=500000") && s.Contains("--targetdatabase SalesDb")),
                "Orders loads with batches of 500,000 rows (target connection string)");
            Check(backend.Sql.Any(s => s.StartsWith("LOAD OrderLines_restore_") && s.Contains("--targetserver") && !s.Contains("--targetconnectstring")),
                "the default batch size keeps the discrete target options");
            Check(backend.Sql.Any(s => s.StartsWith("LOAD OrderLines_restore_") && s.Contains("--method Physical") && s.Contains("--degree -3")), "OrderLines (above 10 GB) loads with degree -3");
            Check(backend.Sql.Any(s => s.StartsWith("LOAD Orders_restore_") && s.Contains("--method Physical") && s.Contains("--degree 8")), "Orders loads with the degree typed, 8");
            Check(backend.Sql.Any(s => s.StartsWith("LOAD Customers_restore_") && s.Contains("--method None") && !s.Contains("--degree")), "Customers (below 500 MB) loads with one stream, method None");
        }
        Check(model.Runs.Single(r => r.Target.Name == "OrderLines").State == RunState.Failed, "OrderLines failed");
        Check(model.Runs.Single(r => r.Target.Name == "OrderLines").IsLogOpen, "the log of a failed table opens by itself");

        // The summary: rows from FastTransfer's totals (else the statistics), time and throughputs per table, the totals,
        // the markdown in Output and Copy summary.
        RunItem customersRun = model.Runs.Single(r => r.Target.Name == "Customers");
        RunItem ordersDone = model.Runs.Single(r => r.Target.Name == "Orders");
        Check(customersRun.Result?.Rows == FakeBackend.CustomersRowsLoaded, "the rows of FastTransfer's 'Total rows' line");
        Check(ordersDone.Result?.Rows == ordersDone.Target.Rows && ordersDone.Result.DataBytes == ordersDone.Target.Table.DataBytes, "without that line, the rows and size of the backup statistics");
        Check(ordersDone.Result!.Elapsed > TimeSpan.FromMilliseconds(500) && ordersDone.Status.Contains(" rows/s · ≈ ") && ordersDone.Status.EndsWith("B/s"),
            "a table restored shows its time and throughputs: " + ordersDone.Status);
        Check(model.RunSummary.StartsWith("3 of 4 tables restored (1 failed) in ") && model.RunSummary.Contains("backup data ≈"), "the totals of the run: " + model.RunSummary);
        lock (backend.Reports)
        {
            Check(backend.Reports.Count == 1 && backend.Reports[0].Contains("| Table") && backend.Reports[0].Contains("OrderLines: FastTransfer failed"), "the summary goes to Output › FastRestore");
            if (backend.Reports.Count > 0) File.WriteAllText(Path.Combine(_output, $"db-summary-{_theme}.md"), backend.Reports[0]);
        }

        Check(model.CopySummaryCommand.CanExecute(null), "Copy summary at the end");
        // A long log opens on its tail; scrolled up by the user, it stays there as lines arrive; back at the bottom, it follows.
        RunItem ordersRun = model.Runs.First(r => r.Target.Name == "Orders");
        for (int i = 1; i <= 80; i++) ordersRun.Append($"INF line {i} of the FastTransfer log");
        ordersRun.IsLogOpen = true;
        await Task.Delay(400);
        TextBox ordersLog = Find<TextBox>(window, t => t.IsVisible && t.Text.Contains("line 80 of"));
        Check(ordersLog.VerticalOffset > 0 && LogTail.IsAtTail(ordersLog), "an opened log shows its tail");
        await Snapshot(window, "db-4-run");
        ordersLog.ScrollToVerticalOffset(0);
        await Task.Delay(200);
        ordersRun.Append("INF line 81 of the FastTransfer log");
        await Task.Delay(400);
        Check(ordersLog.VerticalOffset == 0, "a log scrolled up by the user stays where it is when a line arrives");
        ordersLog.ScrollToVerticalOffset(double.MaxValue);
        await Task.Delay(200);
        ordersRun.Append("INF line 82 of the FastTransfer log");
        await Task.Delay(400);
        Check(ordersLog.Text.Contains("line 82 of") && LogTail.IsAtTail(ordersLog), "back at the bottom, the log follows again");

        // Back from the end: the tables just restored exist now, from FastRestore: Overwrite to redo them.
        Check(model.CanGoBack, "Back works at the end");
        model.BackCommand.Execute(null);
        await Until(() => model.Step == DatabaseStep.Targets && orders.State == TargetState.ExistsFromFastRestore, "the names are checked again after Back");
        Check(!model.CanGoNext && model.Targets.Single(t => t.Name == "OrderLines").State == TargetState.Free, "restored tables need Overwrite, the failed one is free");
        await Snapshot(window, "db-5-back");

        // Overwrite asks first: no leaves everything as it is; yes restores again.
        model.ToggleOverwriteAllCommand.Execute(null);
        Check(model.CanGoNext, "Overwrite makes them ready");
        answer = false;
        model.NextCommand.Execute(null);
        await Task.Delay(200);
        Check(confirmations == 1 && model.Step == DatabaseStep.Targets, "refusing the confirmation keeps the names step");
        answer = true;
        model.NextCommand.Execute(null);
        await Until(() => model.Finished, "the overwrite restores end", 30);
        Check(confirmations == 2, "the overwrite was confirmed");
        lock (backend.Sql) Check(backend.Sql.Any(s => s.Contains("DROP TABLE [Sales].[Orders_restore_")), "the restored table was dropped before being recreated");

        // The confirmation itself: the tables listed, a red button, Cancel as the default button.
        var confirm = new ConfirmOverwriteWindow(new[] { "[SalesDb].[Sales].[Orders_restore_20261120]", "[SalesDb].[Sales].[OrderLines_restore_20261120]", "[SalesDb].[archive].[Returns]" }) { Owner = window };
        confirm.Show();
        await Task.Delay(200);
        Button overwrite = Find<Button>(confirm, b => b.Content is string s && s.StartsWith("Overwrite"));
        Button cancel = Find<Button>(confirm, b => (b.Content as string) == "Cancel");
        Check((string)overwrite.Content == "Overwrite 3 tables" && overwrite.Background is SolidColorBrush red && red.Color == Color.FromRgb(0xC4, 0x2B, 0x1C),
            "the overwrite button is red and counts the tables");
        Check(cancel.IsDefault && cancel.IsCancel && !overwrite.IsDefault, "Cancel is the default button");
        Check(Find<ListBox>(confirm, l => true).Items.Count == 3, "the tables are listed");
        await Snapshot(confirm, "db-6-confirm-overwrite");
        confirm.Close();

        // About: the link under the logo asks the backend; the window lists the versions and FastTransfer, Copy
        // diagnostics hides the user's folders and name.
        Check(Find<TextBlock>(window, t => t.Inlines.OfType<System.Windows.Documents.Hyperlink>().Any(h => h.Command == model.AboutCommand)) is not null, "an About link in the header");
        FastRestore.Core.AboutInfo? asked = null;
        model.ShowAbout = info => asked = info;
        model.AboutCommand.Execute(null);
        Check(asked?.ExtensionVersion == "0.2.0-smoke", "About asks the backend");
        var about = new AboutWindow(asked!) { Owner = window };
        about.Show();
        await Task.Delay(200);
        Check(Find<TextBox>(about, t => t.Text == "valid, signed by Architecture & Performance") is not null, "About shows the signature");
        Check(Find<TextBlock>(about, t => t.Text.Contains("commercial components under a separate license")) is not null, "About states the commercial license of FastTransfer");
        Check(Find<TextBlock>(about, t => t.Inlines.OfType<System.Windows.Documents.Hyperlink>().Any(h => (h.Tag as string) == "https://fasttransfer.arpe.io")) is not null,
            "About links to the FastTransfer website");
        Check(about.Diagnostics.Contains(@"%USERPROFILE%\Tools\FT\FastTransfer.exe") && about.Diagnostics.Contains(": arpemsbackup_adbc_driver.dll (SHA-256 1a2b3c4d5e6f)") &&
              !about.Diagnostics.Contains("smoke\\") && !about.Diagnostics.Contains("SalesDb") && !about.Diagnostics.Contains("SS2025"),
            "the diagnostics have no server, database, user folder nor name");
        await Snapshot(about, "about");
        about.Close();
        window.Close();
    }

    /// <summary>
    /// The Databases folder: backup files picked (two databases in them, a text file), the database chosen, its restore
    /// points; then the SQL Server browser.
    /// </summary>
    private static async Task FilesScenario()
    {
        var node = ObjectExplorerNode.FromNavigationContext(@"Server[@Name='localhost\SS2025']/DatabasesFolder");
        var backend = new FakeBackend { Indexed = true };
        var model = new DatabaseRestoreViewModel(backend, node);
        var window = new DatabaseRestoreWindow(model);
        string[] files = { @"D:\Backups\SalesDb_FULL_1.bak", @"D:\Backups\SalesDb_FULL_2.bak", @"D:\Backups\SalesDb_DIFF_1.bak", @"D:\Backups\HrDb.bak", @"D:\Backups\readme.txt" };
        model.PickFiles = () => files;
        Show(window);

        await Until(() => model.Step == DatabaseStep.BackupFiles, "the backup files step opens");
        Check(model.FromFiles && model.Title == "Restore tables from backup files", "files mode title: " + model.Title);
        Check(!model.NextCommand.CanExecute(null), "Next waits for files");
        await Snapshot(window, "files-0-empty");

        model.AddFilesCommand.Execute(null);
        model.AddFilesCommand.Execute(null);
        Check(model.BackupFilePaths.Count == 5, "the files are added once each");
        Check(model.NextText == "Read the files >" && model.NextCommand.CanExecute(null), "Next reads the files");
        model.NextCommand.Execute(null);
        await Until(() => !model.IsBusy && model.BackupDatabases.Count > 0, "the files are read");
        Check(model.Step == DatabaseStep.BackupFiles && model.ShowBackupDatabases, "two databases: the user chooses");
        Check(model.FilesProblems?.Contains("readme.txt") == true, "the text file is reported: " + model.FilesProblems);
        Check(!model.NextCommand.CanExecute(null), "Next waits for the database");
        model.SelectedBackupDatabase = "SalesDb";
        await Snapshot(window, "files-1-read");

        model.NextCommand.Execute(null);
        await Until(() => model.Step == DatabaseStep.RestorePoint && model.Picker.SelectedPoint is not null, "the restore points of SalesDb");
        Check(model.Title == "Restore tables of SalesDb from backup files" && backend.Source.Database == "SalesDb", "the chosen database is the source");
        RestorePoint point = model.Picker.SelectedPoint!.Point;
        Check(point.IsRestorable && point.Files.Count == 3, $"the latest point reads the two stripes and the diff ({point.Files.Count} files)");
        await Snapshot(window, "files-2-point");

        model.NextCommand.Execute(null);
        await Until(() => !model.IsBusy && model.Tables.Count > 0, "the tables of the files are listed", 20);
        model.BackCommand.Execute(null);
        model.BackCommand.Execute(null);
        Check(model.Step == DatabaseStep.BackupFiles, "Back returns to the files");

        // Removing a file: read again.
        model.SelectedBackupFile = model.BackupFilePaths.Last();
        model.RemoveFileCommand.Execute(null);
        Check(model.BackupFilePaths.Count == 4 && model.NextText == "Read the files >" && model.FilesProblems is null, "another set of files is read again");
        window.Close();

        // The SQL Server browser: drives, a folder, backup files only unless All files.
        var browser = new ServerFileBrowserViewModel(backend, default);
        var browserWindow = new ServerFileBrowserWindow(browser);
        Show(browserWindow);
        await Until(() => !browser.IsLoading && browser.Items.Count == 2, "the drives of the server");
        await browser.OpenAsync(@"D:\Backups");
        Check(browser.Path == @"D:\Backups\" && browser.Items.Count == 4, $"a folder and three backup files ({browser.Items.Count})");
        browser.AllFiles = true;
        Check(browser.Items.Count == 5, "All files shows the text file");
        await Snapshot(browserWindow, "files-3-server-browser");
        browser.UpCommand.Execute(null);
        await Until(() => !browser.IsLoading && browser.Path == @"D:\", "Up opens the parent folder");
        browserWindow.Close();
    }

    /// <summary>A driver without catalog: a copyable error with Options...; then a catalog without statistics: a warning.</summary>
    private static async Task DriverScenario()
    {
        var node = ObjectExplorerNode.FromNavigationContext(@"Server[@Name='localhost\SS2025']/Database[@Name='SalesDb']");
        var backend = new FakeBackend { Indexed = true, TablesMode = "nocatalog" };
        var model = new DatabaseRestoreViewModel(backend, node);
        var window = new DatabaseRestoreWindow(model);
        Show(window);
        await Until(() => !model.IsBusy && model.Picker.SelectedPoint is not null, "a restore point is selected");
        model.NextCommand.Execute(null);
        await Until(() => !model.IsBusy && model.Error is not null, "the driver error shows");
        Check(model.NeedsOptions && model.CopyErrorCommand.CanExecute(null), "the error offers Copy and Options...");
        await Snapshot(window, "db-0-nocatalog");

        backend.TablesMode = "nostats";
        model.BackCommand.Execute(null);
        model.NextCommand.Execute(null);
        await Until(() => !model.IsBusy && model.Tables.Count > 0, "the tables without statistics are listed");
        Check(model.TablesWarning is not null && model.Tables.All(t => t.Reserved.Length == 0 && t.RowsText.Length == 0), "a warning and empty statistics");
        await Snapshot(window, "db-0-nostats");
        window.Close();
    }

    private static async Task TableScenario()
    {
        var node = ObjectExplorerNode.FromNavigationContext(@"Server[@Name='localhost\SS2025']/Database[@Name='SalesDb']/Table[@Name='Orders' and @Schema='Sales']");
        var backend = new FakeBackend();
        var model = new RestoreWizardViewModel(backend, node);
        var window = new RestoreWizardWindow(model);
        int confirmations = 0;
        model.ConfirmOverwrite = _ => { confirmations++; return true; };
        Show(window);

        await Until(() => !model.IsBusy && model.SelectedPoint is not null, "a restore point is selected");
        await Snapshot(window, "table-1-point");
        model.NextCommand.Execute(null);

        // Orders_restore_<date> already exists, restored earlier by FastRestore: Overwrite is offered, the name is not usable as is.
        await Until(() => model.CanOverwrite, "an earlier FastRestore table offers Overwrite");
        Check(!model.NameIsFree && (model.NameStatus ?? string.Empty).Contains("tick Overwrite"), "the existing name asks for Overwrite");

        // An empty suffix: the table itself in its own schema, a usable name in another schema of the same database.
        model.Suffix = string.Empty;
        await Until(() => (model.NameStatus ?? string.Empty).Contains("source table itself"), "an empty suffix in the same schema is the table itself");
        Check(!model.NameIsFree && model.TargetName is null, "the table itself is never a target");
        model.TargetSchema = "archive";
        await Until(() => model.NameIsFree && model.TargetName == "Orders", "in another schema the suffix may be empty");
        model.TargetSchema = "Sales";

        model.Suffix = "_restore_{yyyyMMdd_HHmm}";
        await Until(() => model.NameIsFree, "the target name is free");
        await Snapshot(window, "table-2-target");
        model.NextCommand.Execute(null);
        await Until(() => model.Ddl is not null, "the summary is ready");
        Check(model.Columns.Any(c => c.Name == "Total" && c.Type.StartsWith("AS ")), "the computed column of the live table is recreated");
        await Snapshot(window, "table-3-summary");
        model.NextCommand.Execute(null);
        await Until(() => model.Finished, "the restore ends", 30);
        await Snapshot(window, "table-4-run");
        Check(model.CanGoBack, "Back works at the end (table)");
        model.BackCommand.Execute(null);
        await Until(() => model.Step == WizardStep.Target && model.CanOverwrite, "the restored name may be overwritten after Back");
        Check(!model.CanGoNext, "an existing name needs Overwrite");

        // Overwrite, ARCHIVE and Columnstore: confirmed, dropped, recreated on ARCHIVE, then the index i0.
        model.Overwrite = true;
        model.Filegroup = "ARCHIVE";
        model.Compression = "Columnstore";
        await Snapshot(window, "table-5-overwrite");
        Check(model.CanGoNext, "Overwrite makes the name usable");
        model.NextCommand.Execute(null);
        await Until(() => model.Ddl is not null && model.Step == WizardStep.Summary, "the summary is ready again");
        Check((model.StorageText ?? string.Empty).Contains("ARCHIVE") && (model.Ddl ?? string.Empty).Contains("COLUMNSTORE INDEX [i0]"), "the summary shows the storage");
        model.NextCommand.Execute(null);
        await Until(() => model.Finished, "the overwrite restore ends", 30);
        Check(confirmations == 1, "the overwrite was confirmed");
        Check((model.RunStatus ?? string.Empty).StartsWith("✔ [Sales].[Orders_restore_") && System.Text.RegularExpressions.Regex.IsMatch(model.RunStatus!, @" · [\d.,]+ m?s\.$"), "the run status gives the time: " + model.RunStatus);
        lock (backend.Reports) Check(backend.Reports.Count(r => r.Contains("Sales.Orders")) >= 1, "the table wizard writes its summary to Output");
        Check(model.CopySummaryCommand.CanExecute(null), "Copy summary at the end of the table wizard");
        lock (backend.Sql)
        {
            Check(backend.Sql.Any(s => s.Contains("DROP TABLE [Sales].[Orders_restore_")), "the restored table was dropped first");
            int create = backend.Sql.FindLastIndex(s => s.Contains("CREATE TABLE [Sales].[Orders_restore_") && s.Contains("CREATE CLUSTERED COLUMNSTORE INDEX [i0] ON [Sales].[Orders_restore_") && s.Contains("] ON [ARCHIVE];"));
            int load = backend.Sql.FindLastIndex(s => s.StartsWith("LOAD Orders_restore_"));
            Check(create >= 0 && load > create, "the index i0 on ARCHIVE, created with the table before the load");
        }

        window.Close();
    }
}
