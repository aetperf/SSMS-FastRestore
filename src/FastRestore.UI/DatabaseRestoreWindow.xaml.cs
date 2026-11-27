using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace FastRestore.UI;

public partial class DatabaseRestoreWindow : Window
{
    private readonly DatabaseRestoreViewModel _model;

    /// <summary>
    /// Backup files, as the option says: the Windows file dialog (on this machine, where FastTransfer reads them), or the
    /// disks of the SQL Server (SSMS's Locate Backup File).
    /// </summary>
    private System.Collections.Generic.IReadOnlyList<string>? PickFiles()
    {
        if (_model.FileBrowser == FastRestore.Core.Backups.BackupFileBrowser.SqlServer)
            return ServerFileBrowserWindow.Ask(this, _model.NewServerBrowser());

        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Backup files",
            Multiselect = true,
            CheckFileExists = true,
            Filter = "Backup files (*.bak;*.dif;*.diff;*.trn;*.log;*.tlog)|*.bak;*.dif;*.diff;*.trn;*.log;*.tlog|All files (*.*)|*.*",
        };
        return dialog.ShowDialog(this) == true ? dialog.FileNames : null;
    }

    public DatabaseRestoreWindow(DatabaseRestoreViewModel model)
    {
        _model = model;
        DataContext = model;
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(System.Globalization.CultureInfo.CurrentCulture.IetfLanguageTag);
        InitializeComponent();
        model.CloseRequested += (_, _) => Close();
        model.ConfirmOverwrite = tables => ConfirmOverwriteWindow.Ask(this, tables);
        model.ShowAbout = info => AboutWindow.Open(this, info);
        model.PickFiles = PickFiles;
        Loaded += async (_, _) => await model.StartAsync();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_model.CanClose
            && MessageBox.Show(this, "Restores are running. Cancel them and close?", "FastRestore", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            e.Cancel = true;
            return;
        }

        _model.Shutdown();
        base.OnClosing(e);
    }
}
