using System.Windows.Controls;

namespace FastRestore.UI;

/// <summary>Calendar, time line, backups of the day and files of the chosen point; DataContext a <see cref="RestorePointPickerViewModel"/>.</summary>
public partial class RestorePointPicker : UserControl
{
    public RestorePointPicker() => InitializeComponent();

    /// <summary>A point chosen on the time line is shown in the list of the day (a day can have hundreds of log backups).</summary>
    private void OnPointSelected(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox list && list.SelectedItem is not null) list.ScrollIntoView(list.SelectedItem);
    }
}
