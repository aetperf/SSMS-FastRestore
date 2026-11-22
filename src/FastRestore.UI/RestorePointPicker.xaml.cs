using System.Windows.Controls;

namespace FastRestore.UI;

/// <summary>Calendar, backups of the day and files of the chosen point; DataContext a <see cref="RestorePointPickerViewModel"/>.</summary>
public partial class RestorePointPicker : UserControl
{
    public RestorePointPicker() => InitializeComponent();
}
