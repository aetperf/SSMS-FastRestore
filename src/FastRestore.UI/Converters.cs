using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using FastRestore.Core.Backups;

namespace FastRestore.UI;

/// <summary>Visible when the bound step (any enum: <see cref="WizardStep"/>, <see cref="DatabaseStep"/>) is the one given as parameter.</summary>
public sealed class StepVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Enum step && parameter is string name && step.ToString() == name ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>A length (an ActualHeight...) times the fraction given as parameter ("0.45"): a maximum size relative to a container.</summary>
public sealed class FractionConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double length && parameter is string p && double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out double fraction)
            ? Math.Max(0, length * fraction)
            : double.PositiveInfinity;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Visible when the value is true, or a non-empty string, or any other non-null object.</summary>
public sealed class VisibleWhenConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture)
    {
        bool visible = value switch
        {
            bool b => b,
            string s => !string.IsNullOrEmpty(s),
            null => false,
            _ => true,
        };
        if (parameter is string p && p == "invert") visible = !visible;
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
