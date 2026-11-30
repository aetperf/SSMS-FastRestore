using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace FastRestore.UI.Smoke;

/// <summary>
/// The SSMS scenes of the database video, real mouse input in the running SSMS 22 (do not touch the mouse):
/// before, the tables of tpch_100 unfolded, then a right-click on tpch_100 with a zoom on its context menu and the
/// FastRestore entry; after, the Tables folder refreshed (the three restored tables appear), Select Top 1000 Rows of
/// the restored part and the standard report Disk Usage by Top Tables. The camera follows each step.
/// </summary>
internal static partial class Program
{
    /// <summary>tpch_100 and Tables unfolded (the tables before the restore), then the FastRestore entry of its menu.</summary>
    private static async Task<PointF> DatabaseIntroAsync(SsmsScene scene, RemoteTreeView tree, IntPtr database)
    {
        RemoteTreeView.RECT node = tree.TextRect(database);
        _recorder.ZoomTo(TreeFocus(scene, node.Top - node.Height * 2, node.Top + node.Height * 24), maxZoom: 2.2, milliseconds: 900);
        await Task.Delay(1200);

        await DoubleClickItemAsync(tree, database);
        IntPtr tables = await WaitChildAsync(tree, database, "Tables");
        await Task.Delay(900);
        await DoubleClickItemAsync(tree, tables);
        await WaitChildAsync(tree, tables, "dbo." + DemoTables.Last());
        await Task.Delay(2500);

        AutomationElement entry = await RightClickAsync(scene, tree, database, DatabaseMenuText);
        await Task.Delay(1200);
        await MoveToMenuItemAsync(entry);
        await Task.Delay(900);
        return _recorder.Pointer;
    }

    /// <summary>After the restore: Tables refreshed, Select Top 1000 Rows of the restored part, Disk Usage by Top Tables.</summary>
    private static async Task DatabaseOutroAsync(SsmsScene scene, System.Drawing.Rectangle region, IReadOnlyList<string> restored, string restoredPart, int partColumns)
    {
        Key(VkMenu);
        SetForegroundWindow(scene.Main);
        await Task.Delay(400);

        using var tree = new RemoteTreeView(scene.Tree);
        IntPtr server = tree.Roots().First();
        IntPtr database = tree.Find(tree.Find(server, t => t == "Databases"), t => t == DemoDatabase);
        IntPtr tables = tree.Find(database, t => t == "Tables");
        RemoteTreeView.RECT top = tree.TextRect(database);
        RectangleF treeFocus = TreeFocus(scene, top.Top - top.Height * 2, top.Top + top.Height * 27);
        _recorder.ZoomTo(treeFocus, maxZoom: 2.2, milliseconds: 1000);
        await Task.Delay(1500);

        // Refresh: the restored tables appear in the list.
        AutomationElement refresh = await RightClickAsync(scene, tree, tables, "Refresh");
        await Task.Delay(700);
        await ClickMenuItemAsync(refresh);
        _recorder.ZoomTo(treeFocus, maxZoom: 2.2, milliseconds: 700);
        IntPtr part = IntPtr.Zero;
        foreach (string name in restored)
        {
            IntPtr item = await WaitChildAsync(tree, tables, DemoSchema + "." + name);
            if (name == restoredPart) part = item;
        }

        await Task.Delay(3000);

        // Select Top 1000 Rows of the restored part (demo data): the query window, then its results.
        AutomationElement select = await RightClickAsync(scene, tree, part, "Select Top 1000 Rows");
        await Task.Delay(1000);
        await ClickMenuItemAsync(select);
        SetCursorPos(5, 5);
        _recorder.ZoomTo(DocumentFocus(scene, region, 1.0), milliseconds: 1000);
        await Task.Delay(5000);
        CheckServerNodeHidden(scene, tree, "the query window");

        // The columns of the query selected and replaced by COUNT(*), run again (F5): the 20,000,000 rows.
        await CountRowsAsync(scene, region, partColumns);
        await Task.Delay(4500);

        // The standard report Disk Usage by Top Tables of tpch_100.
        _recorder.ZoomTo(treeFocus, maxZoom: 2.2, milliseconds: 900);
        await Task.Delay(1000);
        AutomationElement reports = await RightClickAsync(scene, tree, database, "Reports", submenus: 2);
        await Task.Delay(900);
        await MoveToMenuItemAsync(reports);
        AutomationElement standard = await OpenSubmenuAsync(reports, "Standard Reports");
        await Task.Delay(600);
        await MoveToMenuItemAsync(standard, horizontalFirst: true);
        AutomationElement topTables = await OpenSubmenuAsync(standard, "Disk Usage by Top Tables");
        await Task.Delay(600);
        await MoveToMenuItemAsync(topTables, horizontalFirst: true);
        await Task.Delay(700);
        await ClickMenuItemAsync(topTables, moved: true);
        SetCursorPos(5, 5);
        _recorder.ZoomTo(DocumentFocus(scene, region, 0.8), milliseconds: 1000);
        await Task.Delay(10000);
        CheckServerNodeHidden(scene, tree, "the report");
    }

    // ---- The query ----

    /// <summary>
    /// In the editor of Select Top 1000 Rows (SELECT TOP (1000) [first column] on line 1, one column a line, then
    /// FROM): a click in the editor, the caret after "SELECT TOP (1000) ", the columns selected with the keyboard
    /// (Shift+Down line by line, then Shift+End: the selection grows on screen), COUNT(*) typed over them, F5. No UI
    /// Automation search here: with a results grid open, a search in SSMS reads every cell of it.
    /// </summary>
    private static async Task CountRowsAsync(SsmsScene scene, System.Drawing.Rectangle region, int columns)
    {
        // The camera on the script, top left of the documents; a click right of its first lines.
        RectangleF documents = DocumentFocus(scene, region, 1.0);
        _recorder.ZoomTo(DocumentFocus(scene, region, 0.55), maxZoom: 2.2, milliseconds: 900);
        await Task.Delay(1000);
        await RealMoveAsync((int)(documents.Left + documents.Width * 0.45), (int)(documents.Top + documents.Height * 0.12));
        await Task.Delay(300);
        _recorder.Click();
        MouseButton(LeftDown, LeftUp);
        await Task.Delay(500);
        _recorder.HidePointer();
        SetCursorPos(5, 5);

        // Line 1, after "SELECT TOP (1000) ".
        KeyWith(VkControl, VkHome);
        await Task.Delay(400);
        for (int i = 0; i < "SELECT TOP (1000) ".Length; i++)
        {
            KeyWith(0, VkRight);
            await Task.Delay(25);
        }

        await Task.Delay(500);
        for (int line = 1; line < columns; line++)
        {
            KeyWith(VkShift, VkDown);
            await Task.Delay(220);
        }

        KeyWith(VkShift, VkEnd);
        await Task.Delay(1000);

        foreach (char c in "COUNT(*)")
        {
            TypeChar(c);
            await Task.Delay(160);
        }

        await Task.Delay(900);
        Key(VkF5);
    }

    private const byte VkShift = 0x10, VkControl = 0x11, VkDown = 0x28, VkRight = 0x27, VkEnd = 0x23, VkHome = 0x24;

    /// <summary>A key of the navigation block (extended), with a modifier held (0: none).</summary>
    private static void KeyWith(byte modifier, byte key)
    {
        if (modifier != 0) keybd_event(modifier, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, 1, UIntPtr.Zero);
        keybd_event(key, 0, 1 | 2, UIntPtr.Zero);
        if (modifier != 0) keybd_event(modifier, 0, 2, UIntPtr.Zero);
    }

    private static void TypeChar(char c)
    {
        var inputs = new[]
        {
            new Input { Type = 1, Keyboard = new KeyboardInput { Scan = c, Flags = 0x0004 } },          // KEYEVENTF_UNICODE
            new Input { Type = 1, Keyboard = new KeyboardInput { Scan = c, Flags = 0x0004 | 0x0002 } }, // + KEYUP
        };
        SendInput((uint)inputs.Length, inputs, System.Runtime.InteropServices.Marshal.SizeOf<Input>());
    }

    private const byte VkF5 = 0x74;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public IntPtr Extra;
    }

    /// <summary>INPUT with its union sized for MOUSEINPUT, the largest member (40 bytes on 64 bits).</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [System.Runtime.InteropServices.FieldOffset(0)] public uint Type;
        [System.Runtime.InteropServices.FieldOffset(8)] public KeyboardInput Keyboard;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    // ---- The camera ----

    /// <summary>Object Explorer between two heights of the screen.</summary>
    private static RectangleF TreeFocus(SsmsScene scene, int top, int bottom) =>
        RectangleF.FromLTRB((float)scene.ExplorerPane.Left, Math.Max(top, (float)scene.ExplorerPane.Top), (float)scene.ExplorerPane.Right, Math.Min(bottom, (float)scene.ExplorerPane.Bottom));

    /// <summary>The documents of SSMS (right of Object Explorer) in the region: the top-left part, <paramref name="part"/> of it.</summary>
    private static RectangleF DocumentFocus(SsmsScene scene, System.Drawing.Rectangle region, double part)
    {
        float left = (float)scene.ExplorerPane.Right, top = (float)scene.ExplorerPane.Top;
        return new RectangleF(left, top, (float)((region.Right - left) * part), (float)((scene.ExplorerPane.Bottom - top) * part));
    }

    // ---- Context menus ----

    /// <summary>
    /// A right-click on a tree item, the camera on the item and its menu (with room on the right for
    /// <paramref name="submenus"/> levels of submenus); the menu item named <paramref name="entry"/>.
    /// </summary>
    private static async Task<AutomationElement> RightClickAsync(SsmsScene scene, RemoteTreeView tree, IntPtr item, string entry, int submenus = 0)
    {
        tree.EnsureVisible(item);
        await Task.Delay(200);
        RemoteTreeView.RECT node = tree.TextRect(item);
        await RealMoveAsync(node.CenterX, node.CenterY);
        await Task.Delay(400);
        _recorder.Click();
        MouseButton(RightDown, RightUp);
        AutomationElement found = await WaitMenuEntryAsync(entry, near: node);
        AutomationElement menu = TreeWalker.ControlViewWalker.GetParent(found);
        if (!GetWindowRect((IntPtr)menu.Current.NativeWindowHandle, out RemoteTreeView.RECT box)) throw new InvalidOperationException("The context menu cannot be located.");

        int margin = (int)(30 * GetDpiForSystem() / 96.0);
        int right = box.Right + submenus * (box.Right - box.Left);
        var focus = RectangleF.FromLTRB(Math.Min(node.Left, box.Left) - margin, Math.Min(node.Top, box.Top) - margin, Math.Max(node.Right, right) + margin, Math.Max(node.Bottom, box.Bottom) + margin);
        _recorder.ZoomTo(focus, maxZoom: 2.6, milliseconds: 900);
        return found;
    }

    /// <summary>The pointer on a menu item (along its row first, for an item of a submenu that just opened).</summary>
    private static async Task MoveToMenuItemAsync(AutomationElement item, bool horizontalFirst = false)
    {
        System.Windows.Rect r = item.Current.BoundingRectangle;
        int x = (int)(r.Left + Math.Min(r.Width / 2, 88 * GetDpiForSystem() / 96.0));
        int y = (int)(r.Top + r.Height / 2);
        if (horizontalFirst) await RealMoveAsync(x, (int)_recorder.Pointer.Y);
        await RealMoveAsync(x, y);
    }

    /// <summary>
    /// A click on a menu item: a real click when the item under the pointer is that one, otherwise through UI
    /// Automation (the click shown at the same place).
    /// </summary>
    private static async Task ClickMenuItemAsync(AutomationElement item, bool moved = false)
    {
        if (!moved) await MoveToMenuItemAsync(item);
        await Task.Delay(400);
        _recorder.Click();
        string name = item.Current.Name;
        AutomationElement? under = null;
        try
        {
            PointF p = _recorder.Pointer;
            under = AutomationElement.FromPoint(new System.Windows.Point(p.X, p.Y));
        }
        catch (ElementNotAvailableException)
        {
        }

        if (under is not null && under.Current.Name == name) MouseButton(LeftDown, LeftUp);
        else await InvokeAsync(item);
    }

    /// <summary>The submenu of an item the pointer is on: opened by the hover, or else through UI Automation.</summary>
    private static async Task<AutomationElement> OpenSubmenuAsync(AutomationElement parent, string text)
    {
        try
        {
            return await WaitMenuEntryAsync(text, attempts: 25);
        }
        catch (TimeoutException)
        {
            if (parent.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out object pattern)) ((ExpandCollapsePattern)pattern).Expand();
            return await WaitMenuEntryAsync(text);
        }
    }

    private static Task InvokeAsync(AutomationElement item) => Task.Run(() =>
    {
        if (item.TryGetCurrentPattern(InvokePattern.Pattern, out object pattern)) ((InvokePattern)pattern).Invoke();
        else throw new InvalidOperationException($"\"{item.Current.Name}\" cannot be invoked.");
    });

    // ---- Privacy ----

    /// <summary>The server node of Object Explorer names the Windows user: never in view.</summary>
    private static void CheckServerNodeHidden(SsmsScene scene, RemoteTreeView tree, string where)
    {
        RemoteTreeView.RECT server = tree.TextRect(tree.Roots().First());
        // Scrolled out of view, its rectangle is above the top of the tree window.
        if (!GetWindowRect(scene.Tree, out RemoteTreeView.RECT view)) view.Top = (int)scene.ExplorerPane.Top + 40;
        if (!server.IsEmpty && server.Bottom > view.Top + 2) PrivacyFailure($"{where}: the server node of Object Explorer is in view");
    }

    private static bool _privacyFailed;

    private static void PrivacyFailure(string message)
    {
        lock (Failures)
        {
            _privacyFailed = true;
            Failures.Add("Privacy: " + message);
        }
    }
}
