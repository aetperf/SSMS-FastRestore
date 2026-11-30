using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using FastRestore.Core.Backups;
using Microsoft.VisualStudio.PlatformUI;

namespace FastRestore.UI;

/// <summary>
/// A month calendar that follows the SSMS theme: a green square on the days whose latest restorable point is a full
/// backup, a green circle when it is a differential, nothing (and not selectable) on the other days.
/// </summary>
public sealed class RestoreCalendarControl : UserControl
{
    public static readonly DependencyProperty DaysProperty = DependencyProperty.Register(
        nameof(Days), typeof(IReadOnlyDictionary<DateTime, RestoreDay>), typeof(RestoreCalendarControl),
        new PropertyMetadata(null, (d, _) => ((RestoreCalendarControl)d).OnDaysChanged()));

    public static readonly DependencyProperty SelectedDateProperty = DependencyProperty.Register(
        nameof(SelectedDate), typeof(DateTime?), typeof(RestoreCalendarControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((RestoreCalendarControl)d).OnSelectedDateChanged()));

    private static readonly Brush Restorable = Frozen(Color.FromRgb(0x2E, 0x9E, 0x4F));
    private static readonly Brush Accent = Frozen(Color.FromRgb(0x1E, 0x78, 0xD7));

    private readonly TextBlock _month = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly UniformGrid _grid = new() { Columns = 7, Rows = 7 };
    private DateTime _displayMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);

    public RestoreCalendarControl()
    {
        var previous = NavigationButton("‹", -1);
        var next = NavigationButton("›", 1);
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6), LastChildFill = true };
        DockPanel.SetDock(previous, Dock.Left);
        DockPanel.SetDock(next, Dock.Right);
        header.Children.Add(previous);
        header.Children.Add(next);
        header.Children.Add(_month);

        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(_grid);
        Content = root;
        Width = 7 * 36;
        Build();
    }

    public IReadOnlyDictionary<DateTime, RestoreDay>? Days
    {
        get => (IReadOnlyDictionary<DateTime, RestoreDay>?)GetValue(DaysProperty);
        set => SetValue(DaysProperty, value);
    }

    public DateTime? SelectedDate
    {
        get => (DateTime?)GetValue(SelectedDateProperty);
        set => SetValue(SelectedDateProperty, value);
    }

    private void OnDaysChanged()
    {
        if (SelectedDate is DateTime selected) _displayMonth = new DateTime(selected.Year, selected.Month, 1);
        else if (Days is { Count: > 0 } days) _displayMonth = FirstOfMonth(days.Keys.Max());
        Build();
    }

    private void OnSelectedDateChanged()
    {
        if (SelectedDate is DateTime selected) _displayMonth = FirstOfMonth(selected);
        Build();
    }

    private static DateTime FirstOfMonth(DateTime d) => new(d.Year, d.Month, 1);

    private Button NavigationButton(string text, int months)
    {
        var button = new Button { Content = text, Width = 28, Height = 24, FontSize = 14, Padding = new Thickness(0), BorderThickness = new Thickness(0), Cursor = System.Windows.Input.Cursors.Hand };
        button.SetResourceReference(BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);
        button.SetResourceReference(ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
        button.Click += (_, _) =>
        {
            _displayMonth = _displayMonth.AddMonths(months);
            Build();
        };
        return button;
    }

    private void Build()
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        _month.Text = _displayMonth.ToString("MMMM yyyy", culture);
        _month.SetResourceReference(TextBlock.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
        _grid.Children.Clear();

        DayOfWeek first = culture.DateTimeFormat.FirstDayOfWeek;
        for (int i = 0; i < 7; i++)
        {
            var name = new TextBlock
            {
                Text = culture.DateTimeFormat.GetShortestDayName((DayOfWeek)(((int)first + i) % 7)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Opacity = 0.65,
                Margin = new Thickness(0, 0, 0, 4),
            };
            name.SetResourceReference(TextBlock.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            _grid.Children.Add(name);
        }

        int offset = ((int)_displayMonth.DayOfWeek - (int)first + 7) % 7;
        DateTime day = _displayMonth.AddDays(-offset);
        for (int i = 0; i < 42; i++, day = day.AddDays(1)) _grid.Children.Add(DayCell(day));
    }

    private UIElement DayCell(DateTime date)
    {
        RestoreDay? restoreDay = null;
        Days?.TryGetValue(date, out restoreDay);
        DayMark mark = restoreDay?.Mark ?? DayMark.None;
        bool inMonth = date.Month == _displayMonth.Month;
        bool selected = SelectedDate == date;

        var cell = new Grid { Width = 32, Height = 28 };
        if (mark == DayMark.Differential) cell.Children.Add(new Ellipse { Width = 24, Height = 24, Fill = Restorable });
        if (mark == DayMark.Full) cell.Children.Add(new Rectangle { Width = 23, Height = 23, Fill = Restorable });
        if (mark == DayMark.Log)
            cell.Children.Add(new Polygon { Points = new PointCollection { new Point(16, 0), new Point(31, 26), new Point(1, 26) }, Fill = Restorable });

        var text = new TextBlock
        {
            Text = date.Day.ToString(CultureInfo.CurrentCulture),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = inMonth ? 1 : 0.4,
        };
        if (mark == DayMark.None)
        {
            text.SetResourceReference(TextBlock.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            text.Opacity *= 0.55;
        }
        else
        {
            text.Foreground = Brushes.White;
            text.FontWeight = FontWeights.SemiBold;
        }

        cell.Children.Add(text);
        var frame = new Border
        {
            BorderThickness = new Thickness(selected ? 2 : 0),
            BorderBrush = Accent,
            CornerRadius = new CornerRadius(3),
            Child = cell,
            Margin = new Thickness(1),
            Background = Brushes.Transparent,
        };

        if (mark != DayMark.None)
        {
            frame.Cursor = System.Windows.Input.Cursors.Hand;
            frame.ToolTip = DayToolTip(restoreDay!);
            frame.MouseLeftButtonUp += (_, _) => SelectedDate = date;
        }

        return frame;
    }

    /// <summary>The full and differential backups of the day, one per line; its log backups in one line (there can be hundreds).</summary>
    private static string DayToolTip(RestoreDay day)
    {
        List<string> lines = day.Points.Where(p => p.Kind != RestorePointKind.Log)
            .Select(p => $"{p.FinishDate:HH:mm:ss}  {(p.Kind == RestorePointKind.Differential ? "differential" : "full")}  {(p.IsRestorable ? string.Empty : "(" + p.Describe() + ")")}")
            .ToList();
        List<RestorePoint> logs = day.Points.Where(p => p.Kind == RestorePointKind.Log).ToList();
        if (logs.Count > 0)
            lines.Add($"{logs.Count} log backup(s), {logs.Count(p => p.IsRestorable)} restorable: {logs[0].FinishDate:HH:mm:ss} to {logs[logs.Count - 1].FinishDate:HH:mm:ss}");
        return string.Join(Environment.NewLine, lines);
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
