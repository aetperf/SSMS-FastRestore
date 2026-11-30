using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using FastRestore.Core.Backups;
using Microsoft.VisualStudio.PlatformUI;

namespace FastRestore.UI;

/// <summary>
/// The time line of the selected day, under the calendar: 0 h to 24 h, a square for a full backup, a circle for a
/// differential, a tick for each log backup (the "trn" times). Green when the point is restorable, gray otherwise; the
/// chosen point in the accent color with its time. A click chooses the nearest restorable point.
/// </summary>
public sealed class DayTimelineControl : UserControl
{
    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(
        nameof(Points), typeof(IReadOnlyList<PointItem>), typeof(DayTimelineControl),
        new PropertyMetadata(null, (d, _) => ((DayTimelineControl)d).Build()));

    public static readonly DependencyProperty SelectedPointProperty = DependencyProperty.Register(
        nameof(SelectedPoint), typeof(PointItem), typeof(DayTimelineControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((DayTimelineControl)d).Build()));

    private const double Inset = 8;
    private const double Axis = 30;
    private const double TotalHeight = 62;

    private static readonly Brush Restorable = Frozen(Color.FromRgb(0x2E, 0x9E, 0x4F));
    private static readonly Brush NotRestorable = Frozen(Color.FromRgb(0x9A, 0x9A, 0x9A));
    private static readonly Brush Accent = Frozen(Color.FromRgb(0x1E, 0x78, 0xD7));

    private readonly Canvas _canvas = new() { Height = TotalHeight, Background = Brushes.Transparent, ClipToBounds = true };

    public DayTimelineControl()
    {
        Content = _canvas;
        Height = TotalHeight;
        Width = 7 * 36;
        _canvas.Cursor = Cursors.Hand;
        _canvas.MouseLeftButtonUp += (_, e) => SelectNearest(e.GetPosition(_canvas).X);
        SizeChanged += (_, _) => Build();
    }

    public IReadOnlyList<PointItem>? Points
    {
        get => (IReadOnlyList<PointItem>?)GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public PointItem? SelectedPoint
    {
        get => (PointItem?)GetValue(SelectedPointProperty);
        set => SetValue(SelectedPointProperty, value);
    }

    private double Span => Math.Max(1, (double.IsNaN(Width) ? ActualWidth : Width) - 2 * Inset);

    /// <summary>The place of a time of the day on the line.</summary>
    public static double Fraction(DateTime time) => time.TimeOfDay.TotalSeconds / 86400d;

    private double X(DateTime time) => Inset + Fraction(time) * Span;

    private void SelectNearest(double x)
    {
        PointItem? nearest = Points?.Where(p => p.IsRestorable).OrderBy(p => Math.Abs(X(p.Point.FinishDate) - x)).FirstOrDefault();
        if (nearest is not null) SelectedPoint = nearest;
    }

    private void Build()
    {
        _canvas.Children.Clear();

        // The axis: a tick each hour, a longer one and the hour every six.
        var line = new Line { X1 = Inset, X2 = Inset + Span, Y1 = Axis, Y2 = Axis, StrokeThickness = 1, Opacity = 0.55 };
        line.SetResourceReference(Shape.StrokeProperty, EnvironmentColors.ToolWindowTextBrushKey);
        _canvas.Children.Add(line);
        for (int hour = 0; hour <= 24; hour++)
        {
            bool major = hour % 6 == 0;
            double x = Inset + hour / 24d * Span;
            var tick = new Line { X1 = x, X2 = x, Y1 = Axis, Y2 = Axis + (major ? 6 : 3), StrokeThickness = 1, Opacity = 0.55 };
            tick.SetResourceReference(Shape.StrokeProperty, EnvironmentColors.ToolWindowTextBrushKey);
            _canvas.Children.Add(tick);
            if (!major) continue;
            var label = new TextBlock { Text = hour.ToString("00", CultureInfo.InvariantCulture), FontSize = 10, Opacity = 0.7, Width = 20, TextAlignment = TextAlignment.Center, IsHitTestVisible = false };
            label.SetResourceReference(TextBlock.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            Canvas.SetLeft(label, x - 10);
            Canvas.SetTop(label, Axis + 7);
            _canvas.Children.Add(label);
        }

        IReadOnlyList<PointItem> points = Points ?? Array.Empty<PointItem>();
        PointItem? selected = SelectedPoint;

        // Log backups first, the full and differential backups over them, the chosen point last.
        foreach (PointItem item in points.Where(p => p.Point.Kind == RestorePointKind.Log && p != selected)) _canvas.Children.Add(Marker(item, false));
        foreach (PointItem item in points.Where(p => p.Point.Kind != RestorePointKind.Log && p != selected)) _canvas.Children.Add(Marker(item, false));
        if (selected is not null && points.Contains(selected))
        {
            _canvas.Children.Add(Marker(selected, true));
            var time = new TextBlock { Text = selected.Time, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Accent, IsHitTestVisible = false };
            time.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double left = Math.Max(0, Math.Min(X(selected.Point.FinishDate) - time.DesiredSize.Width / 2, Inset * 2 + Span - time.DesiredSize.Width));
            Canvas.SetLeft(time, left);
            Canvas.SetTop(time, 0);
            _canvas.Children.Add(time);
        }
    }

    private FrameworkElement Marker(PointItem item, bool selected)
    {
        Brush fill = selected ? Accent : item.IsRestorable ? Restorable : NotRestorable;
        double x = X(item.Point.FinishDate);
        FrameworkElement shape;
        double width;
        switch (item.Point.Kind)
        {
            case RestorePointKind.Log:
                width = selected ? 3 : 2;
                shape = new Rectangle { Width = width, Height = selected ? 16 : 10, Fill = fill };
                Canvas.SetTop(shape, Axis - (selected ? 16 : 10));
                break;
            case RestorePointKind.Differential:
                width = selected ? 11 : 9;
                shape = new Ellipse { Width = width, Height = width, Fill = fill };
                Canvas.SetTop(shape, Axis - width - 1);
                break;
            default:
                width = selected ? 11 : 9;
                shape = new Rectangle { Width = width, Height = width, Fill = fill };
                Canvas.SetTop(shape, Axis - width - 1);
                break;
        }

        Canvas.SetLeft(shape, x - width / 2);
        shape.ToolTip = $"{item.Time}  {item.Kind}{Environment.NewLine}{item.Status}";
        if (item.IsRestorable)
        {
            shape.MouseLeftButtonUp += (_, e) =>
            {
                SelectedPoint = item;
                e.Handled = true;
            };
        }

        return shape;
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
