using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace FastRestore.UI;

public partial class DatabaseRestoreWindow : Window
{
    private readonly DatabaseRestoreViewModel _model;

    public DatabaseRestoreWindow(DatabaseRestoreViewModel model)
    {
        _model = model;
        DataContext = model;
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(System.Globalization.CultureInfo.CurrentCulture.IetfLanguageTag);
        InitializeComponent();
        model.CloseRequested += (_, _) => Close();
        model.Confirm = message => MessageBox.Show(this, message, "FastRestore", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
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

    private void OnLogChanged(object sender, TextChangedEventArgs e) => ((TextBox)sender).ScrollToEnd();
}
