using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace FastRestore.UI.Smoke;

/// <summary>
/// Three stills of the site and the README (ui-demo.ps1 -Only menus): the context menu of Object Explorer with its
/// FastRestore entry, for each place a restore starts from: a table (sales › Tables › dbo.orders), a database (sales),
/// the Databases folder. The node right-clicked and the top of its menu, at the size of the screen, with the large
/// pointer of the videos on the entry. Real mouse input in the running SSMS 22 (do not touch the mouse); the server
/// node, which names the Windows user, is never in a still.
/// </summary>
internal static partial class Program
{
    private const string MenusDatabase = "sales";
    private const string MenusTable = "orders";

    private static async Task MenusDemo()
    {
        SsmsScene scene = FindSsms() ?? throw new InvalidOperationException("SSMS 22 is not running with its Object Explorer: open it and connect it to the test instance.");
        using var tree = new RemoteTreeView(scene.Tree);
        IntPtr server = tree.Roots().First();
        // "Databases (filtered)" when a filter is set on it.
        IntPtr databases = tree.Find(server, t => t == "Databases" || t.StartsWith("Databases (", StringComparison.Ordinal));
        if (databases == IntPtr.Zero)
            throw new InvalidOperationException("No Databases folder in Object Explorer (connect it to the test instance). Roots: " +
                string.Join(" | ", tree.Roots().Select(r => $"[{tree.Text(r).Length} chars, {tree.Children(r).Count()} children: {string.Join(", ", tree.Children(r).Select(tree.Text))}]")));

        Key(VkMenu);
        SetForegroundWindow(scene.Main);
        await Task.Delay(300);
        Key(VkEscape);
        await Task.Delay(300);

        // Databases unfolded if it is not (a double-click: SSMS fills a folder when it unfolds).
        if (!tree.IsExpanded(databases)) await DoubleClickRawAsync(tree, databases);
        IntPtr database = await WaitChildRawAsync(tree, databases, MenusDatabase);

        // The table: sales and its Tables unfolded, sales near the top of the view (room below for the menu).
        if (!tree.IsExpanded(database)) await DoubleClickRawAsync(tree, database);
        IntPtr tables = await WaitChildRawAsync(tree, database, "Tables");
        if (!tree.IsExpanded(tables)) await DoubleClickRawAsync(tree, tables);
        IntPtr table = await WaitChildRawAsync(tree, tables, "dbo." + MenusTable);
        ScrollNear(tree, databases, database, 1);
        await MenuStillAsync(scene, tree, table, MenuText, "menu-table");

        // The database: folded again, the same place.
        tree.Collapse(tables);
        tree.Collapse(database);
        ScrollNear(tree, databases, database, 2);
        await MenuStillAsync(scene, tree, database, DatabaseMenuText, "menu-database");

        // The Databases folder, at the top of the view: the server node above it scrolled out.
        tree.ScrollToTop(databases);
        await Task.Delay(300);
        await MenuStillAsync(scene, tree, databases, BackupSetMenuText, "menu-databases-folder");
    }

    /// <summary><paramref name="item"/> with <paramref name="above"/> siblings above it at the top of the view.</summary>
    private static void ScrollNear(RemoteTreeView tree, IntPtr parent, IntPtr item, int above)
    {
        var all = tree.Children(parent).ToList();
        tree.ScrollToTop(all[Math.Max(0, all.IndexOf(item) - above)]);
    }

    /// <summary>A right-click on the node, the pointer on the FastRestore entry (hovered), a still of the node and the top of the menu.</summary>
    private static async Task MenuStillAsync(SsmsScene scene, RemoteTreeView tree, IntPtr item, string entryText, string name)
    {
        await Task.Delay(400);
        RemoteTreeView.RECT node = tree.TextRect(item);
        // At the end of the label: the menu opens right of it, and the label stays in view.
        SetCursorPos(node.Right - (int)(3 * GetDpiForSystem() / 96.0), node.CenterY);
        await Task.Delay(300);
        MouseButton(RightDown, RightUp);
        AutomationElement entry = await WaitMenuEntryAsync(entryText, near: node);
        AutomationElement menu = TreeWalker.ControlViewWalker.GetParent(entry);
        if (!GetWindowRect((IntPtr)menu.Current.NativeWindowHandle, out RemoteTreeView.RECT box)) throw new InvalidOperationException("The context menu cannot be located.");
        await Task.Delay(500);

        // The entry is the first one of each menu (its UI Automation rectangle can be off by a row: the row is taken
        // from the menu window, as in the videos).
        double dpi = GetDpiForSystem() / 96.0;
        int row = (int)(21 * dpi);
        var tip = new Point(box.Left + (int)(88 * dpi), box.Top + 3 + row / 2);
        SetCursorPos(tip.X, tip.Y);
        await Task.Delay(700);

        // The node with its icon and a row above it, the top of the menu (7 entries).
        int pad = (int)(14 * dpi);
        int nodeRow = node.Bottom - node.Top;
        int top = Math.Min(node.Top - nodeRow - pad / 2, box.Top - pad);
        RemoteTreeView.RECT serverRect = tree.TextRect(tree.Roots().First());
        if (!serverRect.IsEmpty && serverRect.Bottom > top) top = serverRect.Bottom + 1;
        top = Math.Max(top, (int)scene.ExplorerPane.Top + (int)(60 * dpi)); // below the title and the toolbar of Object Explorer
        var crop = Rectangle.FromLTRB(node.Left - (int)(44 * dpi), top, box.Right + pad, Math.Max(node.Bottom, box.Top + 3 + row * 7) + pad);

        using (var still = new Bitmap(crop.Width, crop.Height, PixelFormat.Format24bppRgb))
        {
            using (Graphics g = Graphics.FromImage(still))
            {
                g.CopyFromScreen(crop.Left, crop.Top, 0, 0, crop.Size);
                DrawPointer(g, new PointF(tip.X - crop.Left, tip.Y - crop.Top), (float)(2.2 * dpi / 1.25));
            }

            still.Save(Path.Combine(_output, name + "-light.png"), ImageFormat.Png);
        }

        Key(VkEscape);
        SetCursorPos(5, 5);

        // The server node names the Windows user: never in the still (it may be in view in Object Explorer).
        if (!serverRect.IsEmpty && serverRect.Bottom > crop.Top && serverRect.Top < crop.Bottom) PrivacyFailure($"{name}: the server node is in the still");
        await Task.Delay(500);
    }

    /// <summary>The large pointer of the videos (white, black outline, shadow).</summary>
    private static void DrawPointer(Graphics g, PointF tip, float unit)
    {
        PointF[] arrow = { new(0, 0), new(0, 17), new(4, 13.5f), new(7, 20), new(9.5f, 19), new(6.5f, 12.5f), new(12, 12.5f) };
        PointF[] Shape(float dx, float dy) => Array.ConvertAll(arrow, p => new PointF(tip.X + dx + p.X * unit, tip.Y + dy + p.Y * unit));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var shadow = new SolidBrush(Color.FromArgb(90, 0, 0, 0))) g.FillPolygon(shadow, Shape(3, 4));
        g.FillPolygon(Brushes.White, Shape(0, 0));
        using var outline = new Pen(Color.Black, 2f) { LineJoin = LineJoin.Round };
        g.DrawPolygon(outline, Shape(0, 0));
    }

    /// <summary>A double-click on a tree item, off camera (SSMS fills a folder when it unfolds).</summary>
    private static async Task DoubleClickRawAsync(RemoteTreeView tree, IntPtr item)
    {
        tree.EnsureVisible(item);
        await Task.Delay(300);
        RemoteTreeView.RECT rect = tree.TextRect(item);
        SetCursorPos(rect.CenterX, rect.CenterY);
        await Task.Delay(200);
        MouseButton(LeftDown, LeftUp);
        await Task.Delay(60);
        MouseButton(LeftDown, LeftUp);
        await Task.Delay(800);
    }

    private static async Task<IntPtr> WaitChildRawAsync(RemoteTreeView tree, IntPtr parent, string text)
    {
        for (int i = 0; i < 150; i++)
        {
            IntPtr child = tree.Find(parent, t => string.Equals(t, text, StringComparison.OrdinalIgnoreCase));
            if (child != IntPtr.Zero) return child;
            await Task.Delay(200);
        }

        throw new TimeoutException($"{text} did not show in Object Explorer.");
    }
}
