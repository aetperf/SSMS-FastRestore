using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace FastRestore.UI;

/// <summary>
/// Asks before overwriting tables restored earlier by FastRestore: their list, a red button to go on, Cancel as the
/// default button.
/// </summary>
public partial class ConfirmOverwriteWindow : Window
{
    /// <param name="tables">The tables, <c>[database].[schema].[table]</c>.</param>
    public ConfirmOverwriteWindow(IReadOnlyList<string> tables)
    {
        InitializeComponent();
        Headline.Text = tables.Count == 1 ? "1 table will be overwritten" : $"{tables.Count} tables will be overwritten";
        OverwriteButton.Content = tables.Count == 1 ? "Overwrite the table" : $"Overwrite {tables.Count} tables";
        TableList.ItemsSource = tables.ToList();
    }

    /// <returns>True when the user chose to overwrite.</returns>
    public static bool Ask(Window owner, IReadOnlyList<string> tables)
    {
        var dialog = new ConfirmOverwriteWindow(tables) { Owner = owner, Language = owner.Language };
        return dialog.ShowDialog() == true;
    }

    private void OnOverwrite(object sender, RoutedEventArgs e) => DialogResult = true;
}
