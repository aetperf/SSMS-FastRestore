using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;
using FastRestore.Core;
using FastRestore.UI;
using Microsoft.VisualStudio.Shell;

namespace FastRestore.Vsix;

/// <summary>
/// Adds the FastRestore entries to the Object Explorer context menu of table and database nodes.
/// SSMS has no public API for this: like other SSMS extensions, we reach the Object Explorer tree view through
/// the non-public <c>Tree</c> property of the Object Explorer service, and add our items each time SSMS builds
/// the context menu of the selected node.
/// </summary>
internal sealed class ObjectExplorerMenu
{
    private const string ItemName = "FastRestore.Item";

    private Image? _logo;
    private (Color Color, Size Size) _logoKey;

    private readonly AsyncPackage _package;
    private readonly SsmsApi _ssms;
    private readonly object _objectExplorer;
    private readonly OutputLog _log;
    private readonly HashSet<string> _unknownLogged = new(StringComparer.Ordinal);
    private TreeView? _tree;

    public ObjectExplorerMenu(AsyncPackage package, SsmsApi ssms, object objectExplorer, OutputLog log)
    {
        _package = package;
        _ssms = ssms;
        _objectExplorer = objectExplorer;
        _log = log;
    }

    public void Attach()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _tree = _ssms.GetTree(_objectExplorer);
        if (_tree is null)
        {
            _log.Write($"Object Explorer tree view not found on {_objectExplorer.GetType().FullName}: the FastRestore menus are off.");
            return;
        }

        _tree.ContextMenuStripChanged += OnContextMenuStripChanged;
        _log.Write("Object Explorer context menus attached.");
    }

    public void Detach()
    {
        if (_tree is not null) _tree.ContextMenuStripChanged -= OnContextMenuStripChanged;
        _tree = null;
    }

    private void OnContextMenuStripChanged(object sender, EventArgs e)
    {
        try
        {
            ContextMenuStrip? menu = _tree?.ContextMenuStrip;
            if (_tree is null || menu is null) return;

            // The same strip can come back: never add the entries twice.
            int existing = menu.Items.IndexOfKey(ItemName);
            if (existing >= 0) menu.Items.RemoveAt(existing);

            IReadOnlyList<object> nodes = _ssms.GetSelectedNodes(_objectExplorer);
            if (nodes.Count != 1) return;

            object selected = nodes[0];
            string context = _ssms.GetNavigationContext(selected) ?? string.Empty;
            ObjectExplorerNode node = ObjectExplorerNode.FromNavigationContext(context);
            string? text = node.Kind switch
            {
                NodeKind.Table => "FastRestore Table from Backups...",
                NodeKind.Database => "FastRestore Tables from Backups...",
                NodeKind.Databases => "FastRestore Tables from BackupSet...",
                _ => null,
            };
            if (text is null)
            {
                // the nodes without the entry, once each: what a node SSMS names differently is called
                if (_unknownLogged.Count < 50 && _unknownLogged.Add(context)) _log.Write($"Object Explorer node without FastRestore entry: {context}");
                return;
            }

            var item = new ToolStripMenuItem(text)
            {
                Name = ItemName,
                ForeColor = _tree.ForeColor,
                BackColor = _tree.BackColor,
                Image = Logo(_tree.ForeColor, menu.ImageScalingSize),
            };
            item.Click += (_, _) => Open(node, selected);
            menu.Items.Add(item);
        }
        catch (Exception ex)
        {
            _log.Write("Context menu: " + ex);
        }
    }

    /// <summary>
    /// The A&amp;P logo (white artwork) used as a mask and painted with the text color of the menu, as in the windows:
    /// dark on a light theme, light on a dark one. Kept while the theme and the DPI stay the same.
    /// </summary>
    private Image? Logo(Color color, Size size)
    {
        if (_logo is not null && _logoKey == (color, size)) return _logo;
        try
        {
            using Stream? stream = typeof(ObjectExplorerMenu).Assembly.GetManifestResourceStream("FastRestore.Vsix.arpe-logo.png");
            if (stream is null) return null;
            using var source = new Bitmap(stream);
            var icon = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
            using (Graphics graphics = Graphics.FromImage(icon))
            {
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float scale = Math.Min((float)size.Width / source.Width, (float)size.Height / source.Height);
                int width = (int)Math.Round(source.Width * scale), height = (int)Math.Round(source.Height * scale);
                var target = new Rectangle((size.Width - width) / 2, (size.Height - height) / 2, width, height);

                // Every pixel takes the menu text color and keeps the alpha of the artwork.
                var matrix = new ColorMatrix(new[]
                {
                    new float[] { 0, 0, 0, 0, 0 },
                    new float[] { 0, 0, 0, 0, 0 },
                    new float[] { 0, 0, 0, 0, 0 },
                    new float[] { 0, 0, 0, 1, 0 },
                    new float[] { color.R / 255f, color.G / 255f, color.B / 255f, 0, 1 },
                });
                using var attributes = new ImageAttributes();
                attributes.SetColorMatrix(matrix);
                graphics.DrawImage(source, target, 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
            }

            _logo?.Dispose();
            _logo = icon;
            _logoKey = (color, size);
            return icon;
        }
        catch (Exception ex)
        {
            _log.Write("Menu icon: " + ex.Message);
            return null;
        }
    }

    private void Open(ObjectExplorerNode node, object selected)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _log.Write($"Open {node.Kind}: {node}");
        try
        {
            NodeConnection? connection = _ssms.GetConnection(selected);
            var options = (OptionsPage)_package.GetDialogPage(typeof(OptionsPage));
            // Changed meanwhile in Tools > Options: read them again. SSMS 22 keeps them in its Unified Settings store,
            // which this page's storage does not see.
            options.LoadSettingsFromStorage();
#if !SSMS20
            options.LoadFromUnifiedSettings(_package, _log);
#endif
            var backend = new RestoreBackend(node, connection, options, _package, _log, _ssms.Version);
            // a database: its backups in msdb; the Databases folder: backup files the user picks
            System.Windows.Window window = node.Kind is NodeKind.Database or NodeKind.Databases
                ? new DatabaseRestoreWindow(new DatabaseRestoreViewModel(backend, node))
                : new RestoreWizardWindow(new RestoreWizardViewModel(backend, node));

            // Not modal: SSMS stays usable while a restore runs.
            window.Owner = System.Windows.Application.Current?.MainWindow;
            window.Show();
        }
        catch (Exception ex)
        {
            _log.Write("Open: " + ex);
        }
    }
}
