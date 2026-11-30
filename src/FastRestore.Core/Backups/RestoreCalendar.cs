using System;
using System.Collections.Generic;
using System.Linq;

namespace FastRestore.Core.Backups;

public enum DayMark
{
    /// <summary>No restorable point that day: nothing drawn, not selectable.</summary>
    None,

    /// <summary>The latest restorable point of the day is a full backup: green square.</summary>
    Full,

    /// <summary>The latest restorable point of the day is a differential (full + differential): green circle.</summary>
    Differential,

    /// <summary>The latest restorable point of the day is the end of a log backup (log backups applied): green triangle.</summary>
    Log,
}

/// <summary>The points of one day, for the calendar mark and the day's timeline.</summary>
public sealed class RestoreDay
{
    internal RestoreDay(DateTime date, IReadOnlyList<RestorePoint> points)
    {
        Date = date;
        Points = points;
        Latest = points.Where(p => p.IsRestorable).OrderBy(p => p.FinishDate).LastOrDefault();
    }

    public DateTime Date { get; }

    /// <summary>Every point of the day, restorable or not, oldest first.</summary>
    public IReadOnlyList<RestorePoint> Points { get; }

    /// <summary>The latest restorable point of the day: the default choice.</summary>
    public RestorePoint? Latest { get; }

    public DayMark Mark => Latest?.Kind switch
    {
        null => DayMark.None,
        RestorePointKind.Log => DayMark.Log,
        RestorePointKind.Differential => DayMark.Differential,
        _ => DayMark.Full,
    };
}

public static class RestoreCalendar
{
    /// <summary>The days that have points, by date (server local time).</summary>
    public static IReadOnlyDictionary<DateTime, RestoreDay> ByDay(IEnumerable<RestorePoint> points) =>
        points.GroupBy(p => p.FinishDate.Date)
            .ToDictionary(g => g.Key, g => new RestoreDay(g.Key, g.OrderBy(p => p.FinishDate).ToList()));

    /// <summary>The most recent restorable point, where the calendar opens.</summary>
    public static RestorePoint? MostRecent(IEnumerable<RestorePoint> points) =>
        points.Where(p => p.IsRestorable).OrderBy(p => p.FinishDate).LastOrDefault();
}
