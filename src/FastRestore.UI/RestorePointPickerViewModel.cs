using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using FastRestore.Core.Backups;

namespace FastRestore.UI;

/// <summary>
/// The choice of the restore point: the calendar, the time line and the backups of the selected day, the files of the
/// point. With "Apply log backups", the end of each log backup is a point too.
/// </summary>
public sealed class RestorePointPickerViewModel : ObservableObject
{
    private IReadOnlyList<RestorePoint> _points = Array.Empty<RestorePoint>();
    private IReadOnlyDictionary<DateTime, RestoreDay> _days = new Dictionary<DateTime, RestoreDay>();
    private IReadOnlyList<PointItem> _timelinePoints = Array.Empty<PointItem>();
    private DateTime? _selectedDate;
    private PointItem? _selectedPoint;
    private bool _applyLogs;
    private bool _canApplyLogs = true;
    private string? _applyLogsNote;
    private string _origin = "msdb";

    public IReadOnlyDictionary<DateTime, RestoreDay> Days { get => _days; private set => Set(ref _days, value); }

    public ObservableCollection<PointItem> DayPoints { get; } = new();

    /// <summary>The points of the selected day for the time line: one list, set when the day is.</summary>
    public IReadOnlyList<PointItem> TimelinePoints { get => _timelinePoints; private set => Set(ref _timelinePoints, value); }

    public string PointsSummary
    {
        get
        {
            if (_points.Count == 0) return $"No full or differential backup of this database in {_origin}.";
            int logs = _points.Count(p => p.Kind == RestorePointKind.Log);
            string text = $"{_points.Count(p => p.IsRestorable)} restorable point(s) out of {_points.Count} backup(s) in {_origin}";
            return logs > 0
                ? $"{text}, {logs} of them log backup(s). ■ full, ● differential, ▲ log."
                : $"{text}. ■ full, ● differential.";
        }
    }

    /// <summary>
    /// "Apply log backups": the log backups of the database are shown, and the end of each one can be chosen. The table is
    /// then restored from a full or differential backup and the log backups that follow it, up to that one.
    /// </summary>
    public bool ApplyLogs
    {
        get => _applyLogs;
        set
        {
            if (value && !CanApplyLogs) return;
            if (!Set(ref _applyLogs, value)) return;
            Raise(nameof(TimelineHint));
            _ = Reload?.Invoke(value);
        }
    }

    public bool CanApplyLogs { get => _canApplyLogs; private set => Set(ref _canApplyLogs, value); }

    /// <summary>Why log backups cannot be applied (the FastTransfer installed is too old); null when they can.</summary>
    public string? ApplyLogsNote { get => _applyLogsNote; private set => Set(ref _applyLogsNote, value); }

    /// <summary>The owner reads the points again, with or without the log backups, and calls <see cref="Load"/>.</summary>
    public Func<bool, Task>? Reload { get; set; }

    public string TimelineHint => ApplyLogs
        ? "▲ a log backup: the table as of its end."
        : "Tick Apply log backups to see the log backups (.trn) of the day and restore to the end of one.";

    /// <param name="note">Why not, when <paramref name="supported"/> is false.</param>
    public void SetLogSupport(bool supported, string? note)
    {
        CanApplyLogs = supported;
        ApplyLogsNote = supported ? null : note;
    }

    public DateTime? SelectedDate
    {
        get => _selectedDate;
        set
        {
            if (!Set(ref _selectedDate, value?.Date)) return;
            ShowDay(null);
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

    /// <param name="keep">The time to stay at when the day is shown again (log backups added or removed): the point of
    /// that backup set, else the latest of the day.</param>
    private void ShowDay(RestorePoint? keep)
    {
        DayPoints.Clear();
        RestoreDay? day = _selectedDate is DateTime d && Days.TryGetValue(d, out var found) ? found : null;
        if (day is not null)
        {
            foreach (RestorePoint p in day.Points) DayPoints.Add(new PointItem(p));
        }

        TimelinePoints = DayPoints.ToList();
        PointItem? kept = keep is null ? null : DayPoints.FirstOrDefault(i => i.Point.Set.BackupSetUuid == keep.Set.BackupSetUuid && i.IsRestorable);
        SelectedPoint = kept ?? (day?.Latest is null ? null : DayPoints.FirstOrDefault(i => i.Point == day.Latest));
    }

    /// <summary>Shows the points and selects the most recent restorable one; a day already chosen is kept when it still has points.</summary>
    /// <param name="origin">Where the backups come from, in the summary: <c>msdb</c>, or <c>the files</c> picked.</param>
    public void Load(IReadOnlyList<RestorePoint> points, string origin = "msdb")
    {
        RestorePoint? previous = _selectedPoint?.Point;
        DateTime? previousDate = _points.Count > 0 ? _selectedDate : null;
        _origin = origin;
        _points = points;
        Days = RestoreCalendar.ByDay(points);
        Raise(nameof(PointsSummary));

        DateTime? date = previousDate is DateTime kept && Days.TryGetValue(kept, out RestoreDay? day) && day.Latest is not null
            ? kept
            : RestoreCalendar.MostRecent(points)?.FinishDate.Date;
        if (date == _selectedDate) ShowDay(previous);
        else SelectedDate = date;
    }
}
