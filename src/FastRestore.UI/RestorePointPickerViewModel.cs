using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using FastRestore.Core.Backups;

namespace FastRestore.UI;

/// <summary>The choice of the restore point: the calendar, the backups of the selected day, the files of the point.</summary>
public sealed class RestorePointPickerViewModel : ObservableObject
{
    private IReadOnlyList<RestorePoint> _points = Array.Empty<RestorePoint>();
    private IReadOnlyDictionary<DateTime, RestoreDay> _days = new Dictionary<DateTime, RestoreDay>();
    private DateTime? _selectedDate;
    private PointItem? _selectedPoint;

    public IReadOnlyDictionary<DateTime, RestoreDay> Days { get => _days; private set => Set(ref _days, value); }

    public ObservableCollection<PointItem> DayPoints { get; } = new();

    public string PointsSummary
    {
        get
        {
            if (_points.Count == 0) return $"No full or differential backup of this database in {_origin}.";
            return $"{_points.Count(p => p.IsRestorable)} restorable point(s) out of {_points.Count} backup(s) in {_origin}. ■ full, ● differential.";
        }
    }

    public DateTime? SelectedDate
    {
        get => _selectedDate;
        set
        {
            if (!Set(ref _selectedDate, value?.Date)) return;
            DayPoints.Clear();
            RestoreDay? day = value is DateTime d && Days.TryGetValue(d.Date, out var found) ? found : null;
            if (day is not null)
            {
                foreach (RestorePoint p in day.Points) DayPoints.Add(new PointItem(p));
            }

            SelectedPoint = day?.Latest is null ? null : DayPoints.FirstOrDefault(i => i.Point == day.Latest);
        }
    }

    public PointItem? SelectedPoint
    {
        get => _selectedPoint;
        set
        {
            // Only a restorable point can be chosen.
            if (value is not null && !value.IsRestorable) return;
            Set(ref _selectedPoint, value);
        }
    }

    /// <summary>Shows the points and selects the most recent restorable one.</summary>
    private string _origin = "msdb";

    /// <param name="origin">Where the backups come from, in the summary: <c>msdb</c>, or <c>the files</c> picked.</param>
    public void Load(IReadOnlyList<RestorePoint> points, string origin = "msdb")
    {
        _origin = origin;
        _points = points;
        Days = RestoreCalendar.ByDay(points);
        Raise(nameof(PointsSummary));
        SelectedDate = RestoreCalendar.MostRecent(points)?.FinishDate.Date;
    }
}
