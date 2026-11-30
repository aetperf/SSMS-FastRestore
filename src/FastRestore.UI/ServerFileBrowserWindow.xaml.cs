using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;

namespace FastRestore.UI;

/// <summary>Picks backup files on the disks of the SQL Server (the SqlServer backup file browser).</summary>
public partial class ServerFileBrowserWindow : Window
{
    private readonly ServerFileBrowserViewModel _model;

    public ServerFileBrowserWindow(ServerFileBrowserViewModel model)
    {
        InitializeComponent();
        _model = model;
        DataContext = model;
        Loaded += async (_, _) => await model.StartAsync();
    }

    /// <summary>The files picked (full paths on the server); empty when the window is closed.</summary>
    public IReadOnlyList<string> Picked { get; private set; } = new List<string>();

    /// <returns>The files picked; null when cancelled.</returns>
    public static IReadOnlyList<string>? Ask(Window owner, ServerFileBrowserViewModel model)
    {
        var dialog = new ServerFileBrowserWindow(model) { Owner = owner, Language = owner.Language };
        return dialog.ShowDialog() == true ? dialog.Picked : null;
    }

    private IEnumerable<ServerFileItem> Selected => FileList.SelectedItems.OfType<ServerFileItem>();

    private void OnOk(object sender, RoutedEventArgs e)
    {
        List<ServerFileItem> selected = Selected.ToList();

        // a single folder selected: OK opens it, as the Windows dialog does
        if (selected.Count == 1 && selected[0].IsDirectory)
        {
            _ = _model.OpenAsync(selected[0].FullPath);
            return;
        }

        Picked = selected.Where(i => !i.IsDirectory).Select(i => i.FullPath).ToList();
        if (Picked.Count > 0) DialogResult = true;
    }

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FileList.SelectedItem is not ServerFileItem item) return;
        if (item.IsDirectory) _ = _model.OpenAsync(item.FullPath);
        else
        {
            Picked = new List<string> { item.FullPath };
            DialogResult = true;
        }
    }

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Back && _model.UpCommand.CanExecute(null))
        {
            _model.UpCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnPathKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        _ = _model.OpenAsync(_model.Path.Trim());
        e.Handled = true;
    }
}
