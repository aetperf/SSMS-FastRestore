using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace FastRestore.UI;

public partial class RestoreWizardWindow : Window
{
    private readonly RestoreWizardViewModel _model;

    public RestoreWizardWindow(RestoreWizardViewModel model)
    {
        _model = model;
        DataContext = model;
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(System.Globalization.CultureInfo.CurrentCulture.IetfLanguageTag);
        InitializeComponent();
        model.CloseRequested += (_, _) => Close();
        model.ConfirmOverwrite = tables => ConfirmOverwriteWindow.Ask(this, tables);
        model.ShowAbout = info => AboutWindow.Open(this, info);
        Loaded += async (_, _) => await model.StartAsync();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_model.CanClose
            && MessageBox.Show(this, "A restore is running. Cancel it and close?", "FastRestore", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            e.Cancel = true;
            return;
        }

        _model.Shutdown();
        base.OnClosing(e);
    }
}
