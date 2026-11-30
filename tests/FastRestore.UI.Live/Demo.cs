using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using FastRestore.Core;
using FastRestore.Core.Backups;
using FastRestore.Core.Restore;
using FastRestore.Core.Sql;
using FastRestore.UI;
using FastRestore.Vsix;

namespace FastRestore.UI.Smoke;

/// <summary>
/// <c>FastRestore.UI.Live.exe --demo &lt;output&gt; &lt;server&gt; &lt;FastTransfer.exe&gt; &lt;license&gt;</c>: the two
/// videos of the README (database-restore.gif, table-restore.gif) and its screenshots, on tpch_100. The windows are
/// driven as a user would, with a very large pointer moving to each control before it acts, and pauses to follow.
/// </summary>
internal static partial class Program
{
    private const string DemoDatabase = "tpch_100";
    private const string DemoSchema = "restore";
    private static readonly string[] DemoTables = { "nation", "region", "part" };
    private const string DemoSingleTable = "supplier";

    private static ScreenRecorder _recorder = null!;

    private static int Demo(string[] args)
    {
        _output = args[0];
        _theme = "light";
        _server = args[1];
        _database = DemoDatabase;
        _options = new OptionsPage { FastTransferPath = args[2], LicensePath = args[3], AllowUnsignedFastTransfer = true };
        Directory.CreateDirectory(_output);
        _log = new OutputLog(Path.Combine(_output, "output-pane.txt"));

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Palette(app.Resources, _theme);
        app.DispatcherUnhandledException += (_, e) =>
        {
            Failures.Add("Unhandled on the UI thread: " + e.Exception);
            e.Handled = true;
        };

        // another thread (the recorder): the process ends, the exception is kept
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            File.WriteAllText(Path.Combine(_output, "result-demo.txt"), "Unhandled on another thread: " + e.ExceptionObject);
        app.Startup += async (_, _) =>
        {
            try
            {
                // 5th argument: "database", "table" or "files" for one video only; "logs" for the video of "Apply log
                // backups", which is on another database (DemoLogs.cs) and is recorded only when asked for.
                string only = args.Length > 4 ? args[4] : string.Empty;
                if (only == "logs") await LogsDemo();
                if (only == "menus") await MenusDemo();
                if (only is "" or "database") await DatabaseDemo();
                if (only is "" or "table") await TableDemo();
                if (only is "" or "files") await BackupFilesDemo();
            }
            catch (Exception ex)
            {
                Failures.Add(ex.ToString());
            }
            finally
            {
                File.WriteAllText(Path.Combine(_output, "result-demo.txt"), Failures.Count == 0 ? "OK" : string.Join(Environment.NewLine + Environment.NewLine, Failures));
                app.Shutdown(Failures.Count == 0 ? 0 : 1);
            }
        };
        return app.Run();
    }

    /// <summary>
    /// nation, region and part of tpch_100, from the last differential, into the schema restore, part as a clustered
    /// columnstore; the backup and database files unfolded with ☰, then folded. With SSMS 22 running, it starts in its
    /// Object Explorer: a right-click on tpch_100, the camera zooms on the context menu, the FastRestore entry; then the
    /// camera follows the window, which opens where SSMS opens it.
    /// </summary>
    private static async Task DatabaseDemo()
    {
        var node = ObjectExplorerNode.FromNavigationContext($"Server[@Name='{_server}']/Database[@Name='{DemoDatabase}']");
        var backend = new DemoBackend(Backend(node));
        await DropEarlierDemoTables(backend, DemoTables);
        var model = new DatabaseRestoreViewModel(backend, node);
        var window = new DatabaseRestoreWindow(model);
        model.ConfirmOverwrite = tables => throw new InvalidOperationException("No table should be overwritten: " + string.Join(", ", tables));

        SsmsScene? scene = FindSsms();
        System.Drawing.Rectangle region = default;
        if (scene is null)
        {
            window.Width = 1300;
            window.Height = 800;
            ShowForRecording(window);
            await Until(() => !model.IsBusy && model.Picker.SelectedPoint is not null, "a restore point is selected", 60);
            StartRecording(window, "database-restore.gif");
        }
        else
        {
            // Where SSMS opens the window: its default size, centered on the SSMS window.
            double scale = GetDpiForSystem() / 96.0;
            double width = window.Width * scale, height = window.Height * scale;
            double left = scene.MainWindow.Left + (scene.MainWindow.Width - width) / 2, top = scene.MainWindow.Top + (scene.MainWindow.Height - height) / 2;
            region = System.Drawing.Rectangle.FromLTRB(
                (int)scene.ExplorerPane.Left - 4, (int)Math.Min(scene.ExplorerPane.Top, top) - 4,
                (int)Math.Max(left + width, scene.ExplorerPane.Right) + 4, (int)Math.Max(scene.ExplorerPane.Bottom, top + height) + 2);
            await ObjectExplorerIntroAsync(scene, region, "database-restore.gif", onDatabase: true);
            ClickMenuEntryShown();
            await Task.Delay(700);
            _recorder.ZoomOut(800);
            await Task.Delay(900);
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = left / scale;
            window.Top = top / scale;
            window.Topmost = true;
            window.Show();
            window.Activate();
            await Task.Delay(500);
            // The camera on the window: legible at the width of the GIF.
            _recorder.ZoomTo(new System.Drawing.RectangleF((float)left, (float)top, (float)width, (float)height), maxZoom: 3, milliseconds: 1000);
            await Until(() => !model.IsBusy && model.Picker.SelectedPoint is not null, "a restore point is selected", 60);
        }

        Check(model.Picker.SelectedPoint!.Point.Kind == RestorePointKind.Differential, "the last restore point is a differential");
        await Task.Delay(1500);

        // The last differential, then Next.
        await ClickPointAsync(window);
        await Task.Delay(800);
        await ClickButtonAsync(NextButton(window));
        await Until(() => !model.IsBusy && model.Tables.Count > 0, "the tables of the backup are listed", 600);
        await Task.Delay(1800);

        // ☰: the backup files (the full in several parts, then the diff) and the database files, then folded again.
        var files = (ToggleButton)window.FindName("FilesToggle");
        await ClickAsync(files, () => files.IsChecked = true);
        await Task.Delay(3500);
        await Snapshot(window, "database-0-files");
        await ClickAsync(files, () => files.IsChecked = false);
        await Task.Delay(1200);

        // The three tables.
        DataGrid tables = Find<DataGrid>(window, g => ReferenceEquals(g.ItemsSource, model.TablesView));
        foreach (string name in DemoTables)
        {
            TableItem table = model.Tables.Single(t => t.Schema == "dbo" && t.Name == name);
            CheckBox pick = await RowElementAsync<CheckBox>(tables, table, _ => true);
            await ClickAsync(pick, () => pick.IsChecked = true, pauseAfter: 600);
        }

        model.SelectedTable = model.Tables.Single(t => t.Name == "part");
        await Task.Delay(1200);
        await Snapshot(window, "database-1-tables");
        await ClickButtonAsync(Find<Button>(window, b => (b.Content as string) == "Restore to Database..."));
        await Until(() => model.Step == DatabaseStep.Targets && !model.IsBusy && model.Targets.All(t => t.TargetName.Length > 0), "the target names are checked", 60);
        await Task.Delay(1500);

        // Schema restore for all, Columnstore for part.
        ComboBox schema = Find<ComboBox>(window, c => BindingPath(c, Selector.SelectedItemProperty) == nameof(DatabaseRestoreViewModel.DefaultSchema));
        await ChooseAsync(schema, DemoSchema);
        await Until(() => model.Targets.All(t => t.TargetSchema == DemoSchema && t.State == TargetState.Free), "the tables go to the schema restore", 30);
        await Task.Delay(1000);

        DataGrid targets = Find<DataGrid>(window, g => ReferenceEquals(g.ItemsSource, model.Targets));
        TargetItem part = model.Targets.Single(t => t.Name == "part");
        ComboBox compression = await RowElementAsync<ComboBox>(targets, part, c => BindingPath(c, Selector.SelectedItemProperty) == nameof(TargetItem.Compression));
        await ChooseAsync(compression, "Columnstore");
        await Until(() => model.CanGoNext, "ready to restore", 30);
        await Task.Delay(1500);
        await Snapshot(window, "database-2-targets");

        await ClickButtonAsync(NextButton(window));
        await Until(() => model.Finished, "the restores end", 900);
        foreach (RunItem run in model.Runs) Check(run.State == RunState.Done, $"{run.Title}: {run.State} {run.Status}");
        await Task.Delay(1000);
        await Snapshot(window, "database-3-done");
        await Task.Delay(3500);
        if (scene is null)
        {
            StopRecording();
            window.Close();
            return;
        }

        // Back in SSMS: Close, then the restored tables in Object Explorer, Select Top 1000 Rows of part and the
        // Disk Usage by Top Tables report.
        await ClickButtonAsync(NextButton(window));
        if (window.IsVisible) window.Close();
        var restored = model.Targets.Select(t => t.TargetName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        try
        {
            await DatabaseOutroAsync(scene, region, restored, model.Targets.Single(t => t.Name == "part").TargetName, model.Tables.Single(t => t.Schema == "dbo" && t.Name == "part").Table.Columns.Length);
        }
        finally
        {
            StopRecording();
        }

        // The user name was filmed: no GIF.
        if (_privacyFailed) File.Delete(Path.Combine(_output, "database-restore.gif"));
    }

    /// <summary>
    /// dbo.supplier of tpch_100, from the last differential, into the schema restore. With SSMS 22 running, it starts
    /// in its Object Explorer (DemoSsms.cs) and the wizard opens where SSMS opens it.
    /// </summary>
    private static async Task TableDemo()
    {
        var node = ObjectExplorerNode.FromNavigationContext($"Server[@Name='{_server}']/Database[@Name='{DemoDatabase}']/Table[@Name='{DemoSingleTable}' and @Schema='dbo']");
        var backend = new DemoBackend(Backend(node));
        await DropEarlierDemoTables(backend, new[] { DemoSingleTable });
        var model = new RestoreWizardViewModel(backend, node);
        var window = new RestoreWizardWindow(model);
        model.ConfirmOverwrite = tables => throw new InvalidOperationException("No table should be overwritten: " + string.Join(", ", tables));

        SsmsScene? scene = FindSsms();
        if (scene is null)
        {
            window.Width = 1100;
            window.Height = 760;
            ShowForRecording(window);
            await Until(() => !model.IsBusy && model.SelectedPoint is not null, "a restore point is selected (table)", 60);
            StartRecording(window, "table-restore.gif");
        }
        else
        {
            // Where SSMS opens the wizard: its default size, centered on the SSMS window. The video frames Object
            // Explorer and that place, not the title bar nor the status bar of SSMS.
            double scale = GetDpiForSystem() / 96.0;
            double width = window.Width * scale, height = window.Height * scale;
            double left = scene.MainWindow.Left + (scene.MainWindow.Width - width) / 2, top = scene.MainWindow.Top + (scene.MainWindow.Height - height) / 2;
            System.Drawing.Rectangle region = System.Drawing.Rectangle.FromLTRB(
                (int)scene.ExplorerPane.Left - 4, (int)Math.Min(scene.ExplorerPane.Top, top) - 4,
                (int)Math.Max(left + width, scene.ExplorerPane.Right) + 4, (int)Math.Max(scene.ExplorerPane.Bottom, top + height) + 2);
            await ObjectExplorerIntroAsync(scene, region, "table-restore.gif");
            ClickMenuEntryShown();
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = left / scale;
            window.Top = top / scale;
            window.Topmost = true;
            window.Show();
            window.Activate();
            await Until(() => !model.IsBusy && model.SelectedPoint is not null, "a restore point is selected (table)", 60);
        }

        await Task.Delay(1500);
        await Snapshot(window, "table-1-point");

        await ClickPointAsync(window);
        await Task.Delay(800);
        await ClickButtonAsync(NextButton(window));
        await Until(() => model.Step == WizardStep.Target && !model.IsBusy && model.Target.Schemas.Count > 0, "the target step", 120);
        await Task.Delay(1500);

        ComboBox schema = Find<ComboBox>(window, c => BindingPath(c, Selector.SelectedItemProperty) == nameof(RestoreWizardViewModel.TargetSchema));
        await ChooseAsync(schema, DemoSchema);
        await Until(() => model.NameIsFree, "the name is free in the schema restore", 30);
        await Task.Delay(1800);
        await Snapshot(window, "table-2-target");

        await ClickButtonAsync(NextButton(window));
        await Until(() => model.Step == WizardStep.Summary && model.Ddl is not null, "the summary is ready", 300);
        await Task.Delay(2500);
        await Snapshot(window, "table-3-summary");

        await ClickButtonAsync(NextButton(window));
        await Until(() => model.Finished, "the table restore ends", 600);
        Check(model.Error is null, "the table restore succeeded: " + model.Error);
        await Task.Delay(1000);
        await Snapshot(window, "table-4-done");
        await Task.Delay(3500);
        StopRecording();
        window.Close();
    }

    /// <summary>A restore of an earlier take: dropped only if FastRestore created it (TableDdl.DropCreated).</summary>
    private static async Task DropEarlierDemoTables(IRestoreBackend backend, IEnumerable<string> tables)
    {
        IReadOnlyList<RestorePoint> points = await backend.LoadRestorePointsAsync(false, default);
        RestorePoint last = points.Where(p => p.IsRestorable).OrderByDescending(p => p.FinishDate).First();
        foreach (string table in tables)
        {
            string name = table + RestoreNaming.ExpandSuffix(RestoreNaming.DefaultSuffix, last.FinishDate);
            await backend.ExecuteSqlAsync(backend.Source, TableDdl.DropCreated(DemoSchema, name), default);
        }
    }

    // ---- Recording ----

    private static void ShowForRecording(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = 40;
        window.Top = 24;
        window.Topmost = true;
        window.Show();
        window.Activate();
    }

    /// <summary>
    /// Records the visible frame of the window (DWM extended frame bounds, in device pixels): its Left/Width include the
    /// invisible resize borders, which would show the windows behind.
    /// </summary>
    private static void StartRecording(Window window, string file)
    {
        window.UpdateLayout();
        IntPtr handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if (DwmGetWindowAttribute(handle, DwmwaExtendedFrameBounds, out NativeRect frame, System.Runtime.InteropServices.Marshal.SizeOf<NativeRect>()) != 0)
            throw new InvalidOperationException("The frame of the window cannot be read.");
        var region = new System.Drawing.Rectangle(frame.Left, frame.Top, frame.Right - frame.Left, frame.Bottom - frame.Top);
        _recorder = new ScreenRecorder(Path.Combine(_output, file), region, 1200);
        _recorder.Start();
    }

    private const int DwmwaExtendedFrameBounds = 9;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetDpiForSystem();

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out NativeRect value, int size);

    private static void StopRecording()
    {
        _recorder.Stop();
        _recorder.Dispose();
        if (_recorder.Frames < 10) Failures.Add($"The video has {_recorder.Frames} frame(s): {_recorder.Errors} capture error(s) (the first one is on stderr).");
    }

    // ---- The pointer ----

    private static async Task MoveToAsync(FrameworkElement element, double fx = 0.5, double fy = 0.5)
    {
        element.BringIntoView();
        await Task.Delay(50);
        Point target = element.PointToScreen(new Point(element.ActualWidth * fx, element.ActualHeight * fy));
        System.Drawing.PointF from = _recorder.Pointer;
        double distance = Math.Sqrt(Math.Pow(target.X - from.X, 2) + Math.Pow(target.Y - from.Y, 2));
        int duration = (int)Math.Max(450, Math.Min(1100, 300 + distance * 0.7));
        DateTime start = DateTime.Now;
        while (true)
        {
            double t = Math.Min(1, (DateTime.Now - start).TotalMilliseconds / duration);
            double eased = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
            _recorder.Pointer = new System.Drawing.PointF((float)(from.X + (target.X - from.X) * eased), (float)(from.Y + (target.Y - from.Y) * eased));
            if (t >= 1) break;
            await Task.Delay(15);
        }
    }

    private static async Task ClickAsync(FrameworkElement element, Action act, int pauseAfter = 900)
    {
        await MoveToAsync(element);
        await Task.Delay(250);
        _recorder.Click();
        act();
        await Task.Delay(pauseAfter);
    }

    private static Task ClickButtonAsync(Button button) =>
        ClickAsync(button, () => ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke(), 1200);

    /// <summary>Opens the list, moves to the choice, takes it.</summary>
    private static async Task ChooseAsync(ComboBox combo, object choice)
    {
        await ClickAsync(combo, () => combo.IsDropDownOpen = true, 700);
        combo.UpdateLayout();
        var item = (ComboBoxItem?)combo.ItemContainerGenerator.ContainerFromItem(choice)
                   ?? throw new InvalidOperationException($"No choice {choice} in the list.");
        await ClickAsync(item, () =>
        {
            combo.SelectedItem = choice;
            combo.IsDropDownOpen = false;
        }, 1000);
    }

    /// <summary>The selected restore point of the day's list (the last one, a differential): a click on it.</summary>
    private static async Task ClickPointAsync(Window window)
    {
        ListBox points = Find<ListBox>(window, l => BindingPath(l, Selector.SelectedItemProperty) == "SelectedPoint");
        object selected = points.SelectedItem ?? throw new InvalidOperationException("No restore point selected.");
        var item = (ListBoxItem)points.ItemContainerGenerator.ContainerFromItem(selected);
        await ClickAsync(item, () => points.SelectedItem = selected);
    }

    private static Button NextButton(Window window) =>
        Find<Button>(window, b => b.IsVisible && BindingPath(b, ButtonBase.CommandProperty) == "NextCommand");

    private static async Task<T> RowElementAsync<T>(DataGrid grid, object item, Func<T, bool> match) where T : FrameworkElement
    {
        grid.ScrollIntoView(item);
        grid.UpdateLayout();
        await Task.Delay(100);
        var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(item);
        return Find(row, match);
    }

    private static string? BindingPath(DependencyObject target, DependencyProperty property) =>
        BindingOperations.GetBinding(target, property)?.Path?.Path;
}
