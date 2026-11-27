using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using FastRestore.Core;
using FastRestore.Core.Backups;
using FastRestore.Core.Restore;
using FastRestore.Core.Sql;
using FastRestore.UI;

namespace FastRestore.UI.Smoke;

/// <summary>
/// The backup files video (backupset-restore.gif): with SSMS 22 running, a right-click on Databases in its Object
/// Explorer and "FastRestore Tables from BackupSet...", real mouse input; then the window where SSMS opens it, Add...
/// with the Windows file dialog (its navigation pane, which shows the user's folders, painted over; the folder is
/// opened off camera), the seven files of tpch_100 (six stripes of the full and the differential) picked with a click
/// and a Shift+click, Read the files, the last differential, nation, region and customer into the schema restore.
/// </summary>
internal static partial class Program
{
    private const string BackupSetMenuText = "FastRestore Tables from BackupSet...";
    private const string DemoFilesFolder = @"C:\MSBAKTEST\NOCOMPRESS";
    private static readonly string[] DemoFilesTables = { "nation", "region", "customer" };

    private static async Task BackupFilesDemo()
    {
        var node = ObjectExplorerNode.FromNavigationContext($"Server[@Name='{_server}']/DatabasesFolder");
        var backend = new DemoBackend(Backend(node));
        var model = new DatabaseRestoreViewModel(backend, node);
        var window = new DatabaseRestoreWindow(model);
        model.ConfirmOverwrite = tables => throw new InvalidOperationException("No table should be overwritten: " + string.Join(", ", tables));

        SsmsScene? scene = FindSsms();
        System.Drawing.RectangleF windowRect = default;
        if (scene is null)
        {
            window.Width = 1300;
            window.Height = 800;
            ShowForRecording(window);
            await Until(() => model.Step == DatabaseStep.BackupFiles, "the backup files step", 30);
            StartRecording(window, "backupset-restore.gif");
        }
        else
        {
            double scale = GetDpiForSystem() / 96.0;
            double width = window.Width * scale, height = window.Height * scale;
            double left = scene.MainWindow.Left + (scene.MainWindow.Width - width) / 2, top = scene.MainWindow.Top + (scene.MainWindow.Height - height) / 2;
            var region = System.Drawing.Rectangle.FromLTRB(
                (int)scene.ExplorerPane.Left - 4, (int)Math.Min(scene.ExplorerPane.Top, top) - 4,
                (int)Math.Max(left + width, scene.ExplorerPane.Right) + 4, (int)Math.Max(scene.ExplorerPane.Bottom, top + height) + 2);
            await DatabasesIntroAsync(scene, region);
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
            windowRect = new System.Drawing.RectangleF((float)left, (float)top, (float)width, (float)height);
            _recorder.ZoomTo(windowRect, maxZoom: 3, milliseconds: 1000);
            await Until(() => model.Step == DatabaseStep.BackupFiles, "the backup files step", 30);
        }

        await Task.Delay(1500);

        // Add...: the Windows file dialog, driven from another thread while it runs its modal loop on this one.
        Button add = Find<Button>(window, b => BindingPath(b, ButtonBase.CommandProperty) == nameof(DatabaseRestoreViewModel.AddFilesCommand));
        await MoveToAsync(add);
        await Task.Delay(250);
        _recorder.Click();
        await Task.Delay(300);
        _recorder.Hold();
        Task driving = Task.Run(DriveFileDialogAsync);
        model.AddFilesCommand.Execute(null);
        await driving;
        SetCursorPos(5, 5);
        if (scene is null) _recorder.ZoomOut(900);
        else _recorder.ZoomTo(windowRect, maxZoom: 3, milliseconds: 900);
        Check(model.BackupFilePaths.Count == 7, $"the 7 files of tpch_100 are added ({model.BackupFilePaths.Count})");
        await Task.Delay(1800);
        await Snapshot(window, "backupset-1-files");

        // Read the files: one database, so on to its restore points (the full and the differential).
        await ClickButtonAsync(NextButton(window));
        await Until(() => model.Step == DatabaseStep.RestorePoint && !model.IsBusy && model.Picker.SelectedPoint is not null, "the restore points of the files", 600);
        Check(model.Error is null, "the files are read: " + model.Error);
        RestorePoint point = model.Picker.SelectedPoint!.Point;
        Check(point.Kind == RestorePointKind.Differential, "the last restore point of the files is the differential");
        // A take before: its tables dropped (only those FastRestore created).
        foreach (string table in DemoFilesTables)
            await backend.ExecuteSqlAsync(backend.Source, TableDdl.DropCreated(DemoSchema, table + RestoreNaming.ExpandSuffix(RestoreNaming.DefaultSuffix, point.FinishDate)), default);
        await Task.Delay(1500);
        await Snapshot(window, "backupset-2-point");

        await ClickPointAsync(window);
        await Task.Delay(800);
        await ClickButtonAsync(NextButton(window));
        await Until(() => !model.IsBusy && model.Tables.Count > 0, "the tables of the files are listed", 600);
        await Task.Delay(1500);

        DataGrid tables = Find<DataGrid>(window, g => ReferenceEquals(g.ItemsSource, model.TablesView));
        foreach (string name in DemoFilesTables)
        {
            TableItem table = model.Tables.Single(t => t.Schema == "dbo" && t.Name == name);
            CheckBox pick = await RowElementAsync<CheckBox>(tables, table, _ => true);
            await ClickAsync(pick, () => pick.IsChecked = true, pauseAfter: 600);
        }

        await Task.Delay(1000);
        await ClickButtonAsync(Find<Button>(window, b => (b.Content as string) == "Restore to Database..."));
        await Until(() => model.Step == DatabaseStep.Targets && !model.IsBusy && !model.Target.IsLoading && model.Targets.All(t => t.TargetName.Length > 0), "the target names are checked", 60);
        await Task.Delay(1500);

        ComboBox schema = Find<ComboBox>(window, c => BindingPath(c, Selector.SelectedItemProperty) == nameof(DatabaseRestoreViewModel.DefaultSchema));
        await ChooseAsync(schema, DemoSchema);
        await Until(() => model.Targets.All(t => t.TargetSchema == DemoSchema && t.State == TargetState.Free) && model.CanGoNext, "the tables go to the schema restore", 30);
        await Task.Delay(1500);

        await ClickButtonAsync(NextButton(window));
        await Until(() => model.Finished, "the restores end", 900);
        foreach (RunItem run in model.Runs) Check(run.State == RunState.Done, $"{run.Title}: {run.State} {run.Status}");
        await Task.Delay(1000);
        await Snapshot(window, "backupset-3-done");
        await Task.Delay(3500);
        StopRecording();
        window.Close();
    }

    /// <summary>
    /// Object Explorer with Databases at the top of its view (the server node, which names the Windows user, out of
    /// view), the recording started, a right-click on Databases, the camera on its menu, the pointer on the entry.
    /// </summary>
    private static async Task DatabasesIntroAsync(SsmsScene scene, System.Drawing.Rectangle region)
    {
        using var tree = new RemoteTreeView(scene.Tree);
        IntPtr server = tree.Roots().First();
        IntPtr databases = tree.Find(server, t => t == "Databases");
        if (databases == IntPtr.Zero) throw new InvalidOperationException("No Databases folder in Object Explorer (connect it to the test instance).");

        Key(VkMenu);
        SetForegroundWindow(scene.Main);
        await Task.Delay(300);
        Key(VkEscape);
        await Task.Delay(300);

        // Databases unfolded, off camera (a double-click: SSMS fills a folder when it unfolds), its databases folded
        // (an earlier take of the database video leaves tpch_100 unfolded), Databases on top.
        if (!tree.IsExpanded(databases))
        {
            tree.EnsureVisible(databases);
            await Task.Delay(300);
            RemoteTreeView.RECT folder = tree.TextRect(databases);
            SetCursorPos(folder.CenterX, folder.CenterY);
            await Task.Delay(200);
            MouseButton(LeftDown, LeftUp);
            await Task.Delay(60);
            MouseButton(LeftDown, LeftUp);
            for (int i = 0; i < 100 && tree.Find(databases, t => t == DemoDatabase) == IntPtr.Zero; i++) await Task.Delay(200);
            await Task.Delay(1000);
        }

        foreach (IntPtr database in tree.Children(databases))
            if (tree.IsExpanded(database)) tree.Collapse(database);
        tree.ScrollToTop(databases);
        await Task.Delay(300);
        RemoteTreeView.RECT serverRect = tree.TextRect(server);
        if (!serverRect.IsEmpty && GetWindowRect(scene.Tree, out RemoteTreeView.RECT view) && serverRect.Bottom > view.Top + 2)
            throw new InvalidOperationException("The server node would be in the video: expand Databases, so that it can be scrolled out of view.");

        SetCursorPos(5, 5);
        await Task.Delay(800);
        _recorder = new ScreenRecorder(Path.Combine(_output, "backupset-restore.gif"), region, 1200);
        _recorder.Pointer = new System.Drawing.PointF(region.Left + region.Width * 0.55f, region.Top + region.Height * 0.55f);
        _recorder.Start();
        await Task.Delay(1500);

        RemoteTreeView.RECT node = tree.TextRect(databases);
        _recorder.ZoomTo(TreeFocus(scene, node.Top - node.Height, node.Top + node.Height * 20), maxZoom: 2.2, milliseconds: 900);
        await Task.Delay(1200);
        AutomationElement entry = await RightClickAsync(scene, tree, databases, BackupSetMenuText);
        CheckServerNodeHidden(scene, tree, "the Databases menu");
        await Task.Delay(1200);
        await MoveToMenuItemAsync(entry);
        await Task.Delay(900);
    }

    /// <summary>
    /// The Windows file dialog of Add..., off camera first: the folder of the files opened through the file name box and
    /// the navigation pane painted over. Then on camera: a click on the first file, a Shift+click on the last, Open.
    /// Real mouse input. If anything fails, the dialog is cancelled so that the window does not wait forever.
    /// </summary>
    private static async Task DriveFileDialogAsync()
    {
        AutomationElement? dialog = null;
        try
        {
            dialog = await WaitFileDialogAsync();
            AutomationElement name = dialog.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit), new PropertyCondition(AutomationElement.AutomationIdProperty, "1148")))
                ?? throw new InvalidOperationException("No file name box in the file dialog.");
            name.SetFocus();
            ((ValuePattern)name.GetCurrentPattern(ValuePattern.Pattern)).SetValue(DemoFilesFolder);
            await Task.Delay(200);
            Key(VkReturn);

            List<AutomationElement> files = await WaitFilesAsync(dialog);
            ((ValuePattern)name.GetCurrentPattern(ValuePattern.Pattern)).SetValue(string.Empty);
            AutomationElement? navigation = dialog.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Tree));
            if (navigation is null) throw new InvalidOperationException("No navigation pane found in the file dialog: it could show the user's folders.");
            Rect pane = navigation.Current.BoundingRectangle;
            _recorder.Mask(System.Drawing.Rectangle.FromLTRB((int)pane.Left, (int)pane.Top, (int)pane.Right, (int)pane.Bottom));
            await Task.Delay(500);
            Rect box = dialog.Current.BoundingRectangle;
            _recorder.Pointer = new System.Drawing.PointF((float)(box.Left + box.Width * 0.55), (float)(box.Top + box.Height * 0.5));
            SetCursorPos((int)_recorder.Pointer.X, (int)_recorder.Pointer.Y);
            _recorder.Resume();
            _recorder.ZoomTo(new System.Drawing.RectangleF((float)box.Left, (float)box.Top, (float)box.Width, (float)box.Height), maxZoom: 3, milliseconds: 900);
            await Task.Delay(1500);

            await RealClickAsync(files.First().Current.BoundingRectangle);
            await Task.Delay(700);
            keybd_event(VkShift, 0, 0, UIntPtr.Zero);
            try
            {
                await RealClickAsync(files.Last().Current.BoundingRectangle);
            }
            finally
            {
                keybd_event(VkShift, 0, 2, UIntPtr.Zero);
            }

            await Task.Delay(1200);
            // Open: the Win32 button IDOK of the dialog (not in its UI Automation tree, whatever the language); else Enter.
            IntPtr open = GetDlgItem((IntPtr)dialog.Current.NativeWindowHandle, 1);
            if (open != IntPtr.Zero && IsWindowVisible(open) && GetWindowRect(open, out RemoteTreeView.RECT button) && !button.IsEmpty)
                await RealClickAsync(new Rect(button.Left, button.Top, button.Right - button.Left, button.Bottom - button.Top));
            else
                Key(VkReturn);
            await Task.Delay(400);
            _recorder.Mask(System.Drawing.Rectangle.Empty);
        }
        catch
        {
            _recorder.Resume();
            if (dialog is not null && dialog.TryGetCurrentPattern(WindowPattern.Pattern, out object pattern)) ((WindowPattern)pattern).Close();
            throw;
        }
    }

    private static async Task<AutomationElement> WaitFileDialogAsync()
    {
        // A Win32 enumeration: UI Automation puts an owned dialog under its owner, not under the desktop.
        uint self = (uint)Process.GetCurrentProcess().Id;
        for (int i = 0; i < 100; i++)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid != self || !IsWindowVisible(hwnd)) return true;
                var name = new System.Text.StringBuilder(64);
                GetClassName(hwnd, name, name.Capacity);
                if (name.ToString() != "#32770") return true;
                found = hwnd;
                return false;
            }, IntPtr.Zero);
            if (found != IntPtr.Zero)
            {
                AutomationElement dialog = AutomationElement.FromHandle(found);
                if (!dialog.Current.BoundingRectangle.IsEmpty) return dialog;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("The file dialog did not open.");
    }

    /// <summary>The files listed once the folder is open, in the order shown.</summary>
    private static async Task<List<AutomationElement>> WaitFilesAsync(AutomationElement dialog)
    {
        for (int i = 0; i < 100; i++)
        {
            AutomationElement? view = dialog.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ClassNameProperty, "UIItemsView"));
            if (view is not null)
            {
                List<AutomationElement> items = view.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem))
                    .Cast<AutomationElement>().ToList();
                if (items.Count == 7 && items.All(e => e.Current.Name.StartsWith("tpch_100_", StringComparison.OrdinalIgnoreCase) && !e.Current.BoundingRectangle.IsEmpty))
                {
                    await Task.Delay(600);
                    return items;
                }
            }

            await Task.Delay(150);
        }

        throw new TimeoutException($"The 7 files of {DemoFilesFolder} did not show in the file dialog.");
    }

    /// <summary>The real pointer and the recorded one to the left part of a rectangle (a file name, a button), a real click.</summary>
    private static async Task RealClickAsync(Rect target)
    {
        await RealMoveAsync((int)(target.Left + Math.Min(target.Width / 2, 60 * GetDpiForSystem() / 96.0)), (int)(target.Top + target.Height / 2));
        await Task.Delay(300);
        _recorder.Click();
        MouseButton(LeftDown, LeftUp);
    }

    private const byte VkReturn = 0x0D;

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr dialog, int id);
}
