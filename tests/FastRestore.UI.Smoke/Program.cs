using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FastRestore.Core;
using FastRestore.Core.Restore;
using FastRestore.Core.Sql;
using FastRestore.UI;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;

namespace FastRestore.UI.Smoke;

/// <summary>
/// <c>FastRestore.UI.Smoke.exe &lt;output directory&gt; light|dark</c>: walks both wizards with <see cref="FakeBackend"/>,
/// saves a PNG of each step, writes <c>result.txt</c>, exits 0 when nothing failed.
/// </summary>
internal static class Program
{
    private static readonly List<string> Failures = new();
    private static string _output = ".";
    private static string _theme = "light";

    [STAThread]
    private static int Main(string[] args)
    {
        _output = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "FastRestore.Smoke");
        _theme = args.Length > 1 ? args[1] : "light";
        Directory.CreateDirectory(_output);

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        BusyViewModel.ProgressDelay = TimeSpan.FromSeconds(1);
        Palette(app.Resources, _theme == "dark");
        app.DispatcherUnhandledException += (_, e) =>
        {
            Failures.Add("Unhandled on the UI thread: " + e.Exception);
            e.Handled = true;
        };
        app.Startup += async (_, _) =>
        {
            try
            {
                await DriverScenario();
                await DatabaseScenario();
                await TableScenario();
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

    private static async Task DatabaseScenario()
    {
        var node = ObjectExplorerNode.FromNavigationContext(@"Server[@Name='localhost\SS2025']/Database[@Name='SalesDb']");
        var backend = new FakeBackend();
        var model = new DatabaseRestoreViewModel(backend, node);
        var window = new DatabaseRestoreWindow(model);
        int confirmations = 0;
        bool answer = true;
        model.Confirm = _ => { confirmations++; return answer; };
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

        // "Restore to Database..." is off and grey until a table is picked, then on and blue.
        await Task.Delay(100);
        Button restore = Find<Button>(window, b => (b.Content as string) == "Restore to Database...");
        Check(!restore.IsEnabled, "Restore to Database is off with no table picked");
        await Snapshot(window, "db-2a-nothing-picked");
        model.Tables.First(t => t.Name == "PriceLists").IsPicked = true;
        await Task.Delay(100);
        Check(restore.IsEnabled, "Restore to Database is on once a table is picked");
        Check(restore.Background is SolidColorBrush blue && blue.Color == ((SolidColorBrush)Application.Current.Resources[CommonControlsColors.ButtonDefaultBrushKey]).Color,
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
        }
        Check(model.Runs.Single(r => r.Target.Name == "OrderLines").State == RunState.Failed, "OrderLines failed");
        Check(model.Runs.Single(r => r.Target.Name == "OrderLines").IsLogOpen, "the log of a failed table opens by itself");
        model.Runs.First(r => r.Target.Name == "Orders").IsLogOpen = true;
        await Snapshot(window, "db-4-run");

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
        window.Close();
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
        model.Confirm = _ => { confirmations++; return true; };
        Show(window);

        await Until(() => !model.IsBusy && model.SelectedPoint is not null, "a restore point is selected");
        await Snapshot(window, "table-1-point");
        model.NextCommand.Execute(null);

        // Orders_restore_<date> already exists, restored earlier by FastRestore: Overwrite is offered, the name is not usable as is.
        await Until(() => model.CanOverwrite, "an earlier FastRestore table offers Overwrite");
        Check(!model.NameIsFree && (model.NameStatus ?? string.Empty).Contains("tick Overwrite"), "the existing name asks for Overwrite");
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
        lock (backend.Sql)
        {
            Check(backend.Sql.Any(s => s.Contains("DROP TABLE [Sales].[Orders_restore_")), "the restored table was dropped first");
            int create = backend.Sql.FindLastIndex(s => s.Contains("CREATE TABLE [Sales].[Orders_restore_") && s.Contains("CREATE CLUSTERED COLUMNSTORE INDEX [i0] ON [Sales].[Orders_restore_") && s.Contains("] ON [ARCHIVE];"));
            int load = backend.Sql.FindLastIndex(s => s.StartsWith("LOAD Orders_restore_"));
            Check(create >= 0 && load > create, "the index i0 on ARCHIVE, created with the table before the load");
        }

        window.Close();
    }

    private static T Find<T>(DependencyObject root, Func<T, bool> match) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T found && match(found)) return found;
            try
            {
                return Find(child, match);
            }
            catch (InvalidOperationException)
            {
            }
        }

        throw new InvalidOperationException($"No {typeof(T).Name} found.");
    }

    private static void Show(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = 40;
        window.Top = 40;
        window.ShowActivated = false;
        window.Show();
    }

    private static void Check(bool condition, string what)
    {
        if (!condition) Failures.Add("Check failed: " + what);
    }

    private static async Task Until(Func<bool> condition, string what, int seconds = 10)
    {
        DateTime end = DateTime.Now.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.Now > end) throw new TimeoutException("Timed out waiting until " + what + ". " + string.Join(" | ", Failures));
            await Task.Delay(50);
        }
    }

    private static async Task Snapshot(Window window, string name)
    {
        window.UpdateLayout();
        await Task.Delay(300);
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var content = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)content.ActualWidth + 28, (int)content.ActualHeight + 28, 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (DrawingContext dc = background.RenderOpen()) dc.DrawRectangle(window.Background, null, new Rect(0, 0, bitmap.Width, bitmap.Height));
        bitmap.Render(background);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream file = File.Create(Path.Combine(_output, $"{name}-{_theme}.png"));
        encoder.Save(file);
    }

    /// <summary>The VS theme keys the UI uses, with the colors of the light or dark theme.</summary>
    private static void Palette(ResourceDictionary resources, bool dark)
    {
        void Brush(object key, string light, string darkColor) => resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? darkColor : light));
        Brush(EnvironmentColors.ToolWindowBackgroundBrushKey, "#FFFFFF", "#1F1F1F");
        Brush(EnvironmentColors.ToolWindowTextBrushKey, "#1E1E1E", "#F1F1F1");
        Brush(EnvironmentColors.ToolWindowBorderBrushKey, "#CCCEDB", "#3F3F46");
        Brush(EnvironmentColors.EnvironmentBackgroundBrushKey, "#EAF2FB", "#2D2D30");
        Brush(EnvironmentColors.ComboBoxBackgroundBrushKey, "#FFFFFF", "#333337");
        Brush(EnvironmentColors.ComboBoxTextBrushKey, "#1E1E1E", "#F1F1F1");
        Brush(EnvironmentColors.ComboBoxBorderBrushKey, "#CCCEDB", "#434346");
        Brush(EnvironmentColors.SystemHighlightBrushKey, "#0078D7", "#264F78");
        Brush(EnvironmentColors.SystemHighlightTextBrushKey, "#FFFFFF", "#FFFFFF");
        Brush(CommonControlsColors.ButtonBrushKey, "#ECECF0", "#3F3F46");
        Brush(CommonControlsColors.ButtonTextBrushKey, "#1E1E1E", "#F1F1F1");
        Brush(CommonControlsColors.ButtonBorderBrushKey, "#CCCEDB", "#555555");
        Brush(CommonControlsColors.ButtonDefaultBrushKey, "#0078D4", "#0E639C");
        Brush(CommonControlsColors.ButtonDefaultTextBrushKey, "#FFFFFF", "#FFFFFF");
        Brush(CommonControlsColors.ButtonBorderDefaultBrushKey, "#0078D4", "#1C97EA");
        Brush(CommonControlsColors.ButtonHoverBrushKey, "#E0E3E6", "#505057");
        Brush(CommonControlsColors.ButtonHoverTextBrushKey, "#1E1E1E", "#F1F1F1");
        Brush(CommonControlsColors.ButtonBorderHoverBrushKey, "#0078D4", "#1C97EA");
        Brush(CommonControlsColors.ButtonPressedBrushKey, "#CCE4F7", "#264F78");
        Brush(CommonControlsColors.ButtonPressedTextBrushKey, "#1E1E1E", "#FFFFFF");
        Brush(CommonControlsColors.ButtonBorderPressedBrushKey, "#0078D4", "#1C97EA");
        Brush(CommonControlsColors.ButtonDisabledBrushKey, "#F3F3F3", "#2D2D30");
        Brush(CommonControlsColors.ButtonDisabledTextBrushKey, "#A2A4A5", "#6D6D6D");
        Brush(CommonControlsColors.ButtonBorderDisabledBrushKey, "#CCCEDB", "#3F3F46");
        Brush(VsBrushes.InfoBackgroundKey, "#FFF8DC", "#3A3A22");
        Brush(VsBrushes.InfoTextKey, "#1E1E1E", "#F1F1F1");
        Brush(VsBrushes.ActiveBorderKey, "#999999", "#666666");
    }
}
