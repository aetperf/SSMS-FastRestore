using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace FastRestore.UI.Smoke;

/// <summary>
/// The start of the table video, in the running SSMS 22: Object Explorer scrolled to tpch_100, tpch_100 and Tables
/// expanded by double-clicks, a right-click on dbo.supplier, the pointer on "FastRestore Table from Backups...". Real
/// mouse input (do not touch the mouse meanwhile). The menu is then closed and the same wizard opens where SSMS opens
/// it (centered on its main window), run by this harness: its FastTransfer output carries no personal data, which the
/// wizard in SSMS would show (license holder, Windows profile path). The database video starts the same way, with a
/// right-click on tpch_100 and a zoom on the context menu.
/// </summary>
internal static partial class Program
{
    private const string MenuText = "FastRestore Table from Backups...";
    private const string DatabaseMenuText = "FastRestore Tables from Backups...";

    /// <summary>The SSMS window, its Object Explorer and where the wizard opens; null when SSMS 22 is not running.</summary>
    private sealed class SsmsScene
    {
        public IntPtr Main;
        public IntPtr Tree;
        public System.Windows.Rect ExplorerPane;
        public System.Windows.Rect MainWindow;
    }

    private static SsmsScene? FindSsms()
    {
        Process? ssms = Process.GetProcessesByName("Ssms").FirstOrDefault(p => (p.MainModule?.FileName ?? string.Empty).Contains("Studio 22") && p.MainWindowHandle != IntPtr.Zero);
        if (ssms is null) return null;
        AutomationElement main = AutomationElement.FromHandle(ssms.MainWindowHandle);
        AutomationElement? presenter = main.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.NameProperty, "Object Explorer"), new PropertyCondition(AutomationElement.ClassNameProperty, "ViewPresenter")));
        AutomationElement? pane = main.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.NameProperty, "Object Explorer"), new PropertyCondition(AutomationElement.ClassNameProperty, "GenericPane")));
        AutomationElement? tree = pane is null ? null : TreeWalker.RawViewWalker.GetFirstChild(pane);
        if (presenter is null || tree is null || tree.Current.NativeWindowHandle == 0) return null;
        _ssmsMain = ssms.MainWindowHandle;
        _ssmsProcess = ssms.Id;
        return new SsmsScene
        {
            Main = ssms.MainWindowHandle,
            Tree = (IntPtr)tree.Current.NativeWindowHandle,
            ExplorerPane = presenter.Current.BoundingRectangle,
            MainWindow = main.Current.BoundingRectangle,
        };
    }

    /// <summary>
    /// Scrolls Object Explorer to tpch_100 (the server node, which names the Windows user, out of view), starts
    /// recording, expands tpch_100 and Tables, right-clicks the table and points at the FastRestore entry.
    /// With <paramref name="onDatabase"/>, right-clicks tpch_100 itself, the camera zooms on the context menu and points
    /// at the database entry.
    /// </summary>
    /// <param name="databaseName">The database (tpch_100 by default); <paramref name="tableName"/> the dbo table of the table video.</param>
    /// <returns>The screen point of the menu entry, where the click is shown.</returns>
    private static async Task<System.Drawing.PointF> ObjectExplorerIntroAsync(SsmsScene scene, System.Drawing.Rectangle region, string file, bool onDatabase = false,
        string databaseName = DemoDatabase, string tableName = DemoSingleTable, bool refreshFirst = false)
    {
        using var tree = new RemoteTreeView(scene.Tree);
        IntPtr server = tree.Roots().First();
        IntPtr databases = tree.Find(server, t => t == "Databases");
        IntPtr database = tree.Find(databases, t => t == databaseName);
        if (databases == IntPtr.Zero || database == IntPtr.Zero) throw new InvalidOperationException($"{databaseName} is not in Object Explorer (connect it to the test instance, Databases expanded; refresh Databases for a database created since).");

        // SSMS in front (an Alt press lets a background process do it), no menu left open by a failed take.
        Key(VkMenu);
        SetForegroundWindow(scene.Main);
        await Task.Delay(300);
        Key(VkEscape);
        await Task.Delay(300);

        // The database video (and the one of the log backups) shows the tables before and after: Object Explorer must not
        // show those of an earlier take (dropped since, still in its cache). The database is refreshed first, off camera.
        IntPtr earlierTables = tree.Find(database, t => t == "Tables");
        if ((onDatabase || refreshFirst) && earlierTables != IntPtr.Zero)
        {
            tree.EnsureVisible(database);
            await Task.Delay(300);
            RemoteTreeView.RECT node = tree.TextRect(database);
            SetCursorPos(node.CenterX, node.CenterY);
            await Task.Delay(200);
            MouseButton(RightDown, RightUp);
            await InvokeAsync(await WaitMenuEntryAsync("Refresh", near: node));
            await Task.Delay(2500);
            database = tree.Find(databases, t => t == databaseName);
            earlierTables = tree.Find(database, t => t == "Tables");
        }

        // Folded, as at the start (an earlier take leaves them unfolded).
        if (earlierTables != IntPtr.Zero && tree.IsExpanded(earlierTables)) tree.Collapse(earlierTables);
        if (tree.IsExpanded(database)) tree.Collapse(database);

        if (onDatabase)
        {
            // tpch_100 near the top of the view, two databases above it: room below for its tables and its menu.
            List<IntPtr> all = tree.Children(databases).ToList();
            tree.ScrollToTop(all[Math.Max(0, all.IndexOf(database) - 2)]);
            await Task.Delay(300);
        }
        else
        {
            // The last database first, then tpch_100: it comes to the top of the view.
            tree.EnsureVisible(tree.Children(databases).Last());
            await Task.Delay(300);
            tree.EnsureVisible(database);
            await Task.Delay(300);
        }
        RemoteTreeView.RECT serverRect = tree.TextRect(server);
        if (!serverRect.IsEmpty && serverRect.Bottom > scene.ExplorerPane.Top + 70)
            throw new InvalidOperationException("The server node would be in the video: scroll Object Explorer so that it is not visible.");

        // The real pointer out of the region until the scene starts.
        SetCursorPos(5, 5);
        await Task.Delay(800);

        _recorder = new ScreenRecorder(System.IO.Path.Combine(_output, file), region, 1200);
        _recorder.Pointer = new System.Drawing.PointF(region.Left + region.Width * 0.55f, region.Top + region.Height * 0.55f);
        _recorder.Start();
        await Task.Delay(1500);

        if (onDatabase) return await DatabaseIntroAsync(scene, tree, database);

        await DoubleClickItemAsync(tree, database);
        IntPtr tables = await WaitChildAsync(tree, database, "Tables");
        await Task.Delay(900);
        await DoubleClickItemAsync(tree, tables);
        IntPtr table = await WaitChildAsync(tree, tables, "dbo." + tableName);
        await Task.Delay(1200);

        RemoteTreeView.RECT rect = tree.TextRect(table);
        await RealMoveAsync(rect.CenterX, rect.CenterY);
        await Task.Delay(250);
        _recorder.Click();
        MouseButton(RightDown, RightUp);
        AutomationElement entry = await WaitMenuEntryAsync(MenuText);
        await Task.Delay(1200);
        // The entry is the first one of the menu. Its UI Automation rectangle is off by a row (WinForms menu in a
        // per-monitor DPI-aware SSMS): its row is taken from the menu window instead, 26 pixels high at 125 %.
        AutomationElement menu = TreeWalker.ControlViewWalker.GetParent(entry);
        if (!GetWindowRect((IntPtr)menu.Current.NativeWindowHandle, out RemoteTreeView.RECT box)) throw new InvalidOperationException("The context menu cannot be located.");
        double row = 21 * GetDpiForSystem() / 96.0;
        await RealMoveAsync(box.Left + (int)(88 * GetDpiForSystem() / 96.0), box.Top + 3 + (int)(row / 2));
        await Task.Delay(400);
        return _recorder.Pointer;
    }

    /// <summary>The click on the FastRestore entry, shown; the menu closed without running it.</summary>
    private static void ClickMenuEntryShown()
    {
        _recorder.Click();
        Key(VkEscape);
        // The real pointer out of the way: the recorded one stays on the entry.
        SetCursorPos(5, 5);
    }

    private static async Task DoubleClickItemAsync(RemoteTreeView tree, IntPtr item)
    {
        RemoteTreeView.RECT rect = tree.TextRect(item);
        await RealMoveAsync(rect.CenterX, rect.CenterY);
        await Task.Delay(250);
        _recorder.Click();
        MouseButton(LeftDown, LeftUp);
        await Task.Delay(60);
        MouseButton(LeftDown, LeftUp);
    }

    private static async Task<IntPtr> WaitChildAsync(RemoteTreeView tree, IntPtr parent, string text)
    {
        for (int i = 0; i < 150; i++)
        {
            IntPtr child = tree.Find(parent, t => string.Equals(t, text, StringComparison.OrdinalIgnoreCase));
            if (child != IntPtr.Zero && !tree.TextRect(child).IsEmpty) return child;
            await Task.Delay(200);
        }

        throw new TimeoutException($"{text} did not show in Object Explorer.");
    }

    /// <summary>
    /// A menu item of an open context menu (top-level popup windows only, not the main menu of SSMS). With
    /// <paramref name="near"/>, the one closest to it, for names that several menus have.
    /// </summary>
    private static async Task<AutomationElement> WaitMenuEntryAsync(string text, RemoteTreeView.RECT? near = null, int attempts = 50)
    {
        var condition = new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem), new PropertyCondition(AutomationElement.NameProperty, text));
        for (int i = 0; i < attempts; i++)
        {
            var entries = new List<AutomationElement>();
            foreach (AutomationElement window in MenuWindows())
            {
                try
                {
                    AutomationElement? entry = window.FindFirst(TreeScope.Descendants, condition);
                    if (entry is not null && !entry.Current.IsOffscreen && !entry.Current.BoundingRectangle.IsEmpty) entries.Add(entry);
                }
                catch (Exception ex) when (ex is ElementNotAvailableException or COMException)
                {
                }
            }

            if (entries.Count > 0)
            {
                if (near is not RemoteTreeView.RECT n) return entries[0];
                return entries.OrderBy(e => Math.Abs(e.Current.BoundingRectangle.Top - n.Top) + Math.Abs(e.Current.BoundingRectangle.Left - n.Left)).First();
            }

            await Task.Delay(100);
        }

        throw new TimeoutException($"No \"{text}\" in the context menu: is FastRestore installed in SSMS 22?");
    }

    private static IntPtr _ssmsMain;
    private static int _ssmsProcess;

    /// <summary>
    /// The visible WinForms top-level windows of SSMS other than its main window (Win32 enumeration): its context
    /// menus and their submenus. UI Automation puts them under the main window, and a search there reads every cell
    /// of a results grid.
    /// </summary>
    private static List<AutomationElement> MenuWindows()
    {
        var handles = new List<IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != _ssmsProcess || hwnd == _ssmsMain || !IsWindowVisible(hwnd)) return true;
            var name = new System.Text.StringBuilder(256);
            GetClassName(hwnd, name, name.Capacity);
            if (name.ToString().StartsWith("WindowsForms10.Window", StringComparison.Ordinal)) handles.Add(hwnd);
            return true;
        }, IntPtr.Zero);

        var windows = new List<AutomationElement>();
        foreach (IntPtr hwnd in handles)
        {
            try
            {
                windows.Add(AutomationElement.FromHandle(hwnd));
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or COMException)
            {
            }
        }

        return windows;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr parameter);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int max);

    /// <summary>Moves the real pointer and the recorded one together, eased.</summary>
    private static async Task RealMoveAsync(int x, int y)
    {
        System.Drawing.PointF from = _recorder.Pointer;
        double distance = Math.Sqrt(Math.Pow(x - from.X, 2) + Math.Pow(y - from.Y, 2));
        int duration = (int)Math.Max(450, Math.Min(1100, 300 + distance * 0.7));
        DateTime start = DateTime.Now;
        while (true)
        {
            double t = Math.Min(1, (DateTime.Now - start).TotalMilliseconds / duration);
            double eased = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
            var point = new System.Drawing.PointF((float)(from.X + (x - from.X) * eased), (float)(from.Y + (y - from.Y) * eased));
            _recorder.Pointer = point;
            SetCursorPos((int)point.X, (int)point.Y);
            if (t >= 1) break;
            await Task.Delay(15);
        }
    }

    private const int LeftDown = 0x02, LeftUp = 0x04, RightDown = 0x08, RightUp = 0x10, VkEscape = 0x1B, VkMenu = 0x12;

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RemoteTreeView.RECT rect);

    private static void MouseButton(int down, int up)
    {
        mouse_event(down, 0, 0, 0, UIntPtr.Zero);
        mouse_event(up, 0, 0, 0, UIntPtr.Zero);
    }

    private static void Key(byte key)
    {
        keybd_event(key, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, 2, UIntPtr.Zero);
    }

    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(int flags, int dx, int dy, int data, UIntPtr extra);
    [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, int flags, UIntPtr extra);
}
