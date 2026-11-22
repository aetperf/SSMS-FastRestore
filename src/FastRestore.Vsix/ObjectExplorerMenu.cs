using System;
using System.Collections.Generic;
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
    private const string RootItemName = "FastRestore.Root";

    private readonly AsyncPackage _package;
    private readonly SsmsApi _ssms;
    private readonly object _objectExplorer;
    private readonly OutputLog _log;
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
            int existing = menu.Items.IndexOfKey(RootItemName);
            if (existing >= 0) menu.Items.RemoveAt(existing);

            IReadOnlyList<object> nodes = _ssms.GetSelectedNodes(_objectExplorer);
            if (nodes.Count != 1) return;

            object selected = nodes[0];
            ObjectExplorerNode node = ObjectExplorerNode.FromNavigationContext(_ssms.GetNavigationContext(selected));
            string? text = node.Kind switch
            {
                NodeKind.Table => "Restore table from backup...",
                NodeKind.Database => "Restore tables from backup...",
                _ => null,
            };
            if (text is null) return;

            var root = new ToolStripMenuItem("FastRestore") { Name = RootItemName, ForeColor = _tree.ForeColor, BackColor = _tree.BackColor };
            var item = new ToolStripMenuItem(text) { ForeColor = _tree.ForeColor, BackColor = _tree.BackColor };
            item.Click += (_, _) => Open(node, selected);
            root.DropDownItems.Add(item);
            menu.Items.Add(root);
        }
        catch (Exception ex)
        {
            _log.Write("Context menu: " + ex);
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
            var backend = new RestoreBackend(node, connection, options, _package, _log);
            System.Windows.Window window = node.Kind == NodeKind.Database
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
