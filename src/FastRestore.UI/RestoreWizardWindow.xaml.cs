using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualStudio.PlatformUI;

namespace FastRestore.UI;

public partial class RestoreWizardWindow : DialogWindow
{
    private readonly RestoreWizardViewModel _model;

    public RestoreWizardWindow(RestoreWizardViewModel model)
    {
        _model = model;
        DataContext = model;
        InitializeComponent();
        model.PropertyChanged += OnModelChanged;
        model.CloseRequested += (_, _) => Close();
        Loaded += async (_, _) => await model.StartAsync();
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Calendar range and blacked-out days are not bindable: set them when the days are known,
        // before the model selects a day (selecting a blacked-out day throws).
        if (e.PropertyName != nameof(RestoreWizardViewModel.UnrestorableDays)) return;

        DayCalendar.BlackoutDates.Clear();
        if (_model.FirstDay is DateTime first && _model.LastDay is DateTime last)
        {
            DayCalendar.DisplayDateStart = first;
            DayCalendar.DisplayDateEnd = last;
            foreach (DateTime day in _model.UnrestorableDays.ToList()) DayCalendar.BlackoutDates.Add(new CalendarDateRange(day));
        }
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

    private void OnLogChanged(object sender, TextChangedEventArgs e) => LogBox.ScrollToEnd();
}
