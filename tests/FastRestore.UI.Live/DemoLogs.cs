using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using FastRestore.Core;
using FastRestore.Core.Backups;
using FastRestore.Core.Restore;
using FastRestore.Core.Sql;
using FastRestore.UI;

namespace FastRestore.UI.Smoke;

/// <summary>
/// The video of "Apply log backups" (logs-restore.gif), on the database <c>sales</c> that scripts\ui-demo-logs-db.ps1
/// builds: a full backup, a log backup every few minutes, and most of dbo.orders deleted by mistake after one of them.
/// The table assistant: the box is ticked, the log backups appear in the list and on the time line, the last one
/// before the mistake is chosen, and the table is restored as it was then into the schema restore. With SSMS 22
/// running and its Object Explorer connected (sales in view under Databases), it starts there as the table video does:
/// sales and Tables expanded, a right-click on dbo.orders, the FastRestore entry (real mouse input: do not touch the
/// mouse); the window then opens where SSMS opens it. After the restore, back in SSMS: Tables refreshed (the restored
/// table appears), Select Top 1000 Rows of it, then a query that counts the rows of both tables, side by side. Without
/// SSMS, the window alone is filmed.
/// </summary>
internal static partial class Program
{
    private const string LogsDatabase = "sales";
    private const string LogsTable = "orders";

    private static async Task LogsDemo()
    {
        var node = ObjectExplorerNode.FromNavigationContext($"Server[@Name='{_server}']/Database[@Name='{LogsDatabase}']/Table[@Name='{LogsTable}' and @Schema='dbo']");
        var backend = new DemoBackend(Backend(node));

        // The log backup to restore to: the last one that still holds every order (the mistake is in the next one).
        IReadOnlyList<RestorePoint> all = await backend.LoadRestorePointsAsync(true, default);
        List<RestorePoint> logs = all.Where(p => p.Kind == RestorePointKind.Log && p.IsRestorable).OrderBy(p => p.FinishDate).ToList();
        long live = await backend.LiveRowCountAsync("dbo", LogsTable, default) ?? 0;
        RestorePoint? before = LastLogBeforeTheMistake(logs);
        Check(before is not null, $"{LogsDatabase} has log backups before and after the mistake: run scripts\\ui-demo-logs-db.ps1 first");
        if (before is null) return;

        // The table of an earlier take, restored from the same log backup: dropped only if FastRestore created it.
        await backend.ExecuteSqlAsync(backend.Source, TableDdl.DropCreated(DemoSchema, LogsTable + RestoreNaming.ExpandSuffix(RestoreNaming.DefaultSuffix, before.FinishDate)), default);

        var model = new RestoreWizardViewModel(backend, node);
        var window = new RestoreWizardWindow(model);
        model.ConfirmOverwrite = tables => throw new InvalidOperationException("No table should be overwritten: " + string.Join(", ", tables));
        RestorePointPickerViewModel picker = model.Picker;
        SsmsScene? scene = FindSsms();
        System.Drawing.Rectangle logsRegion = default;
        if (scene is null)
        {
            window.Width = 1100;
            window.Height = 760;
            ShowForRecording(window);
            await Until(() => !model.IsBusy && model.SelectedPoint is not null, "a restore point is selected (logs)", 60);
            StartRecording(window, "logs-restore.gif");
        }
        else
        {
            // As the table video: Object Explorer and the place where SSMS opens the wizard (its default size, centered).
            double scale = GetDpiForSystem() / 96.0;
            double width = window.Width * scale, height = window.Height * scale;
            double left = scene.MainWindow.Left + (scene.MainWindow.Width - width) / 2, top = scene.MainWindow.Top + (scene.MainWindow.Height - height) / 2;
            System.Drawing.Rectangle region = System.Drawing.Rectangle.FromLTRB(
                (int)scene.ExplorerPane.Left - 4, (int)Math.Min(scene.ExplorerPane.Top, top) - 4,
                (int)Math.Max(left + width, scene.ExplorerPane.Right) + 4, (int)Math.Max(scene.ExplorerPane.Bottom, top + height) + 2);
            logsRegion = region;
            await ObjectExplorerIntroAsync(scene, region, "logs-restore.gif", databaseName: LogsDatabase, tableName: LogsTable, refreshFirst: true);
            ClickMenuEntryShown();
            window.WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
            window.Left = left / scale;
            window.Top = top / scale;
            window.Topmost = true;
            window.Show();
            window.Activate();
            await Until(() => !model.IsBusy && model.SelectedPoint is not null, "a restore point is selected (logs)", 60);
        }

        Check(model.SelectedPoint!.Point.Kind == RestorePointKind.Full && !picker.ApplyLogs, "without the box, the point is the full backup");
        await Task.Delay(2500);

        // The box: the log backups of the day come in the list and on the time line.
        CheckBox box = Find<CheckBox>(window, c => BindingPath(c, ToggleButton.IsCheckedProperty) == nameof(RestorePointPickerViewModel.ApplyLogs));
        await ClickAsync(box, () => box.IsChecked = true, 400);
        await Until(() => !model.IsBusy && picker.DayPoints.Any(p => p.Point.Kind == RestorePointKind.Log), "the log backups are listed", 60);
        await Task.Delay(3000);

        // The last log backup before the mistake.
        ListBox points = Find<ListBox>(window, l => BindingPath(l, Selector.SelectedItemProperty) == "SelectedPoint");
        PointItem chosen = picker.DayPoints.First(p => p.Point.Set.BackupSetUuid == before.Set.BackupSetUuid);
        points.ScrollIntoView(chosen);
        points.UpdateLayout();
        await Task.Delay(400);
        var item = (ListBoxItem)points.ItemContainerGenerator.ContainerFromItem(chosen);
        await ClickAsync(item, () => points.SelectedItem = chosen, 600);
        Check(model.SelectedPoint?.Point.Set.BackupSetUuid == before.Set.BackupSetUuid, "the log backup before the mistake is chosen");
        await Task.Delay(2600);
        await Snapshot(window, "logs-1-point");

        await ClickButtonAsync(NextButton(window));
        await Until(() => model.Step == WizardStep.Target && !model.IsBusy && model.Target.Schemas.Count > 0, "the target step (logs)", 120);
        await Task.Delay(1200);
        ComboBox schema = Find<ComboBox>(window, c => BindingPath(c, Selector.SelectedItemProperty) == nameof(RestoreWizardViewModel.TargetSchema));
        await ChooseAsync(schema, DemoSchema);
        await Until(() => model.NameIsFree, "the name is free in the schema restore (logs)", 30);
        await Task.Delay(1500);

        await ClickButtonAsync(NextButton(window));
        await Until(() => model.Step == WizardStep.Summary && (model.Ddl is not null || model.Error is not null), "the summary is ready (logs)", 300);
        Check(model.Error is null, "the table is read with the log applied: " + model.Error);
        Check(model.Command is not null && model.Command.Contains("adbc.arpemsbackup.restore_log=true"), "the command applies the log backups");
        await Task.Delay(3000);

        await ClickButtonAsync(NextButton(window));
        await Until(() => model.Finished, "the table restore ends (logs)", 600);
        Check(model.Error is null, "the table restore succeeded: " + model.Error);
        Check(model.Log.Contains("log backup(s) applied up to LSN"), "the log says up to which LSN the log backups were applied");
        await Task.Delay(scene is null ? 5000 : 3000);
        string restored = LogsTable + RestoreNaming.ExpandSuffix(RestoreNaming.DefaultSuffix, before.FinishDate);
        if (scene is null)
        {
            StopRecording();
            window.Close();
        }
        else
        {
            // Close, then back in SSMS.
            await ClickButtonAsync(NextButton(window));
            if (window.IsVisible) window.Close();
            try
            {
                await LogsOutroAsync(scene, logsRegion, restored);
            }
            finally
            {
                StopRecording();
            }

            // The user name was filmed: no GIF.
            if (_privacyFailed) System.IO.File.Delete(System.IO.Path.Combine(_output, "logs-restore.gif"));
        }

        // The point of it: the restored table has the orders the live one lost.
        long rows = await new DemoBackend(Backend(ObjectExplorerNode.FromNavigationContext(
            $"Server[@Name='{_server}']/Database[@Name='{LogsDatabase}']/Table[@Name='{restored}' and @Schema='{DemoSchema}']"))).LiveRowCountAsync(DemoSchema, restored, default) ?? 0;
        _log.Write($"{DemoSchema}.{restored}: {rows} rows; dbo.{LogsTable} now: {live} rows");
        Check(rows > live, $"the restored table holds the orders deleted since: {rows} rows, {live} in dbo.{LogsTable}");
    }

    /// <summary>
    /// The log backup that ends just before the mistake: the one before the largest log backup, which holds the delete
    /// of 250,000 orders (the others hold 150 inserts each). The row counts the backup gives for a table are not used
    /// for this: with the log applied they can be those of a moment before.
    /// </summary>
    private static RestorePoint? LastLogBeforeTheMistake(List<RestorePoint> logs)
    {
        if (logs.Count < 2) return null;
        int mistake = logs.IndexOf(logs.OrderByDescending(p => p.Set.CompressedSize ?? 0).First());
        _log.Write($"The mistake is in the log backup of {logs[mistake].FinishDate:HH:mm:ss} ({logs[mistake].Set.CompressedSize} bytes), number {mistake + 1} of {logs.Count}");
        return mistake > 0 ? logs[mistake - 1] : null;
    }

    /// <summary>
    /// After the restore, in SSMS: Tables of sales refreshed (the restored table appears), Select Top 1000 Rows of it,
    /// then its query replaced by one that counts both tables (pasted: IntelliSense could change typed names), run.
    /// </summary>
    private static async Task LogsOutroAsync(SsmsScene scene, System.Drawing.Rectangle region, string restored)
    {
        Key(VkMenu);
        SetForegroundWindow(scene.Main);
        await Task.Delay(400);

        using var tree = new RemoteTreeView(scene.Tree);
        IntPtr server = tree.Roots().First();
        IntPtr database = tree.Find(tree.Find(server, t => t == "Databases"), t => t == LogsDatabase);
        IntPtr tables = tree.Find(database, t => t == "Tables");
        RemoteTreeView.RECT top = tree.TextRect(database);
        System.Drawing.RectangleF treeFocus = TreeFocus(scene, top.Top - top.Height * 6, top.Top + top.Height * 14);
        _recorder.ZoomTo(treeFocus, maxZoom: 2.2, milliseconds: 1000);
        await Task.Delay(1500);

        // Refresh: the restored table appears in the list.
        System.Windows.Automation.AutomationElement refresh = await RightClickAsync(scene, tree, tables, "Refresh");
        await Task.Delay(700);
        await ClickMenuItemAsync(refresh);
        _recorder.ZoomTo(treeFocus, maxZoom: 2.2, milliseconds: 700);
        IntPtr table = await WaitChildAsync(tree, tables, DemoSchema + "." + restored);
        await Task.Delay(2500);

        // Select Top 1000 Rows of the restored table: the query window, then its results.
        System.Windows.Automation.AutomationElement select = await RightClickAsync(scene, tree, table, "Select Top 1000 Rows");
        await Task.Delay(1000);
        await ClickMenuItemAsync(select);
        SetCursorPos(5, 5);
        _recorder.ZoomTo(DocumentFocus(scene, region, 1.0), milliseconds: 1000);
        await Task.Delay(5500);
        CheckServerNodeHidden(scene, tree, "the query window");

        // The rows of both tables, side by side: a click in the editor, all of it replaced, F5.
        System.Drawing.RectangleF documents = DocumentFocus(scene, region, 1.0);
        _recorder.ZoomTo(DocumentFocus(scene, region, 0.6), maxZoom: 2.2, milliseconds: 900);
        await Task.Delay(1000);
        await RealMoveAsync((int)(documents.Left + documents.Width * 0.45), (int)(documents.Top + documents.Height * 0.12));
        await Task.Delay(300);
        _recorder.Click();
        MouseButton(LeftDown, LeftUp);
        await Task.Delay(500);
        _recorder.HidePointer();
        SetCursorPos(5, 5);

        // Short lines: the editor of SSMS may be zoomed in (161 % here), and the whole query must be in view.
        string query = string.Join(Environment.NewLine,
            "SELECT",
            $" (SELECT COUNT(*) FROM dbo.{LogsTable})",
            $"   AS {LogsTable}_now,",
            " (SELECT COUNT(*)",
            $"  FROM [{DemoSchema}].[{restored}])",
            $"   AS {LogsTable}_restored;");
        string? kept = System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : null;
        System.Windows.Clipboard.SetText(query);
        KeyWith(VkControl, 0x41); // Ctrl+A
        await Task.Delay(900);
        KeyWith(VkControl, 0x56); // Ctrl+V
        await Task.Delay(300);
        KeyWith(VkControl, VkHome); // the caret back at the start: the editor scrolls back to the left
        if (kept is null) System.Windows.Clipboard.Clear();
        else System.Windows.Clipboard.SetText(kept);
        await Task.Delay(1800);
        _recorder.ZoomTo(DocumentFocus(scene, region, 1.0), milliseconds: 700);
        await Task.Delay(800);
        Key(VkF5);
        await Task.Delay(7000);
        CheckServerNodeHidden(scene, tree, "the count");
    }
}