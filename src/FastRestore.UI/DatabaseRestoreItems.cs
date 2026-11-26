using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Threading;
using FastRestore.Core.Backups;
using FastRestore.Core.Engine;
using FastRestore.Core.FastTransfer;
using FastRestore.Core.Restore;
using FastRestore.Core.Sql;

namespace FastRestore.UI;

/// <summary>A table of the backup in the table list.</summary>
public sealed class TableItem : ObservableObject
{
    private readonly Action _pickedChanged;
    private bool _isPicked;

    private readonly bool _statsMissing;

    public TableItem(BackupTable table, Action pickedChanged, bool statsMissing = false)
    {
        Table = table;
        _statsMissing = statsMissing;
        _pickedChanged = pickedChanged;
        Problem = RestoreTargets.Problem(table);
        Columns = table.Columns.Select(c => new BackupColumnItem(c)).ToList();
    }

    public BackupTable Table { get; }

    public string Schema => Table.Schema;

    public string Name => Table.Name;

    public string FullName => $"{Table.Schema}.{Table.Name}";

    public long Rows => Table.Rows;

    /// <summary>Empty when the driver gave no statistics.</summary>
    public string RowsText => _statsMissing ? string.Empty : Table.Rows.ToString("N0", CultureInfo.CurrentCulture);

    public string Reserved => _statsMissing ? string.Empty : Sizes.Pages(Table.ReservedPages);

    public string Data => _statsMissing ? string.Empty : Sizes.Pages(Table.DataPages);

    /// <summary>The size of the data in the backup; null without statistics.</summary>
    public long? DataBytes => _statsMissing ? null : Table.DataPages * 8192;

    public string Index => _statsMissing ? string.Empty : Sizes.Pages(Table.IndexPages);

    public string Unused => _statsMissing ? string.Empty : Sizes.Pages(Table.UnusedPages);

    public string Created => FormatDate(Table.CreateDate);

    public string Modified => FormatDate(Table.ModifyDate);

    /// <summary>Why it cannot be restored; null when it can.</summary>
    public string? Problem { get; }

    public bool CanRestore => Problem is null;

    public IReadOnlyList<BackupColumnItem> Columns { get; }

    public string Details =>
        $"{FullName}   " + (_statsMissing ? string.Empty : $"{Table.Rows:N0} rows · {Reserved} reserved · ") + $"{Table.Columns.Length} columns" + (string.IsNullOrEmpty(Table.Storage) ? string.Empty : " · " + Table.Storage.Replace('_', ' ')) +
        (Table.Partitions > 1 ? $" · {Table.Partitions} partitions" : string.Empty);

    public bool IsPicked
    {
        get => _isPicked;
        set
        {
            if (value && !CanRestore) value = false;
            if (Set(ref _isPicked, value)) _pickedChanged();
        }
    }

    private static string FormatDate(string? iso) =>
        DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d) ? d.ToString("g", CultureInfo.CurrentCulture) : string.Empty;
}

/// <summary>A column of a backup table, in the details of the selected table.</summary>
public sealed class BackupColumnItem
{
    public BackupColumnItem(BackupTableColumn column)
    {
        Name = column.Name;
        Type = column.Computed && !column.Persisted ? "computed" : column.Type;
        Null = column.Nullable ? "null" : "not null";
        var notes = new List<string>();
        if (column.Identity) notes.Add("identity");
        if (column.Computed) notes.Add((column.Persisted ? "persisted computed " : "computed ") + column.Definition);
        Notes = string.Join(", ", notes);
    }

    public string Name { get; }

    public string Type { get; }

    public string Null { get; }

    public string Notes { get; }
}

/// <summary>A picked table in the naming grid: its target name, whether that name is free, the overwrite choice.</summary>
public sealed class TargetItem : ObservableObject
{
    private readonly Action _changed;
    private readonly Action<TargetItem> _schemaChanged;
    private string _targetName = string.Empty;
    private string _targetSchema;
    private string _targetDatabase = string.Empty;
    private string _filegroup = TableStorage.DefaultFilegroup;
    private string _compression = TableStorage.CompressionChoices[0];
    private string? _compressionNote;
    private string _batchSizeText = BulkBatch.Format(BulkBatch.Default);
    private string _degreeText;
    private TargetState _state;
    private bool _overwrite;

    public TargetItem(TableItem table, Action changed, Action<TargetItem> schemaChanged)
    {
        Table = table;
        _changed = changed;
        _schemaChanged = schemaChanged;
        _targetSchema = table.Schema;
        ColumnstoreProblem = TableStorage.ColumnstoreProblem(RestoreTargets.ColumnsOf(table.Table));
        _degreeText = ParallelDegree.Format(ParallelDegree.Default(table.DataBytes));
    }

    /// <summary>FastTransfer's --degree for this table, as typed; by default from the size of its data (ParallelDegree).</summary>
    public string DegreeText
    {
        get => _degreeText;
        set
        {
            if (value is null || !Set(ref _degreeText, value)) return;
            Raise(nameof(DegreeTip));
            RaiseStatus();
            _changed();
        }
    }

    public int? Degree => ParallelDegree.Parse(DegreeText, out _);

    public string? DegreeProblem
    {
        get
        {
            ParallelDegree.Parse(DegreeText, out string? problem);
            return problem;
        }
    }

    public string DegreeTip =>
        (Degree is int degree ? "Degree " + ParallelDegree.Describe(degree) + ". " : string.Empty) +
        "1: one stream (method None); -N: the cores / N; N: N streams (method Physical). By default 1 below 500 MB of data, -4 up to 10 GB, -3 above.";

    /// <summary>Why the table cannot be a clustered columnstore (column types); null when it can.</summary>
    public string? ColumnstoreProblem { get; }

    /// <summary>The filegroup the table is created on: the default one, or one of the target database.</summary>
    public string Filegroup
    {
        get => _filegroup;
        set
        {
            // A combo box reloading its filegroups pushes null for a moment: the filegroup chosen stays.
            if (!string.IsNullOrWhiteSpace(value)) Set(ref _filegroup, value);
        }
    }

    /// <summary>None, ROW, PAGE or Columnstore; Columnstore on a table that cannot have it becomes PAGE, with a note.</summary>
    public string Compression
    {
        get => _compression;
        set
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            string? note = null;
            if (TableStorage.ParseCompression(value) == TableCompression.Columnstore && ColumnstoreProblem is not null)
            {
                note = ColumnstoreProblem + ": PAGE instead.";
                value = TableStorage.Display(TableCompression.Page);
            }

            Set(ref _compression, value);
            CompressionNote = note;
            RaiseStatus();
        }
    }

    /// <summary>Rows per INSERT BULK sub-batch of the target driver (1,000,000 by default), as typed.</summary>
    public string BatchSizeText
    {
        get => _batchSizeText;
        set
        {
            if (value is null || !Set(ref _batchSizeText, value)) return;
            RaiseStatus();
            _changed();
        }
    }

    public int? BatchSize => BulkBatch.Parse(BatchSizeText, out _);

    public string? BatchSizeProblem
    {
        get
        {
            BulkBatch.Parse(BatchSizeText, out string? problem);
            return problem;
        }
    }

    private void RaiseStatus()
    {
        Raise(nameof(Status));
        Raise(nameof(IsReady));
    }

    public string? CompressionNote
    {
        get => _compressionNote;
        private set
        {
            if (Set(ref _compressionNote, value)) Raise(nameof(Status));
        }
    }

    public TableCompression CompressionValue => TableStorage.ParseCompression(Compression);

    /// <summary>The schema the table is restored into: the source schema by default, any schema of the target database.</summary>
    public string TargetSchema
    {
        get => _targetSchema;
        set
        {
            // A combo box reloading its schemas pushes null for a moment: the schema chosen stays.
            if (string.IsNullOrWhiteSpace(value)) return;
            if (Set(ref _targetSchema, value.Trim())) _schemaChanged(this);
        }
    }

    /// <summary>The target database, for the messages.</summary>
    public string TargetDatabase { get => _targetDatabase; set => Set(ref _targetDatabase, value); }

    public TableItem Table { get; }

    public string Schema => Table.Schema;

    public string Name => Table.Name;

    public long Rows => Table.Rows;

    /// <summary>Empty when the driver gave no statistics.</summary>
    public string RowsText => Table.RowsText;

    public string TargetName { get => _targetName; set => Set(ref _targetName, value); }

    public TargetState State
    {
        get => _state;
        set
        {
            if (!Set(ref _state, value))
            {
                Raise(nameof(Status));
                return;
            }

            if (value != TargetState.ExistsFromFastRestore) Overwrite = false;
            Raise(nameof(Status));
            Raise(nameof(CanOverwrite));
            Raise(nameof(IsReady));
        }
    }

    public string Status
    {
        get
        {
            if (BatchSizeProblem is string problem) return "✖ " + problem;
            if (DegreeProblem is string degreeProblem) return "✖ " + degreeProblem;
            string text = StateText + (CompressionNote is null ? string.Empty : "  ⚠ " + CompressionNote);
            if (CompressionValue == TableCompression.Columnstore && BatchSize is int rows && rows < BulkBatch.ColumnstoreCompressedMinimum)
                text += $"  ⚠ Below {BulkBatch.Format(BulkBatch.ColumnstoreCompressedMinimum)} rows per batch the rows go to the delta store.";
            return text;
        }
    }

    private string StateText => State switch
    {
        TargetState.Free => "✔ Free",
        TargetState.ExistsFromFastRestore => Overwrite ? "⚠ Exists: will be replaced" : "✖ Exists (restored by FastRestore): tick Overwrite",
        TargetState.SchemaMissing => $"✖ No schema [{TargetSchema}] in {TargetDatabase}: choose another schema",
        TargetState.SameAsSource => "✖ Source table itself: add a suffix or change the schema",
        _ => "✖ Exists and was not created by FastRestore: change the suffix or the schema",
    };

    /// <summary>Only a table FastRestore created can be overwritten.</summary>
    public bool CanOverwrite => State == TargetState.ExistsFromFastRestore;

    public bool Overwrite
    {
        get => _overwrite;
        set
        {
            if (value && !CanOverwrite) value = false;
            if (!Set(ref _overwrite, value)) return;
            Raise(nameof(Status));
            Raise(nameof(IsReady));
            _changed();
        }
    }

    public bool IsReady => BatchSizeProblem is null && DegreeProblem is null && (State == TargetState.Free || (State == TargetState.ExistsFromFastRestore && Overwrite));
}

public enum RunState
{
    Queued,
    Running,
    Done,
    Failed,
    Cancelled,
}

/// <summary>A table being restored: its state, a progress bar, its log (opened on demand).</summary>
public sealed class RunItem : ObservableObject
{
    private readonly Dispatcher _dispatcher;
    private readonly StringBuilder _log = new();
    private RunState _state;
    private string _status = "Queued";
    private bool _isLogOpen;
    private bool _logDirty;

    public RunItem(TargetItem target, Dispatcher dispatcher)
    {
        Target = target;
        _dispatcher = dispatcher;
    }

    public TargetItem Target { get; }

    public string Title => $"{Target.Schema}.{Target.Name}  →  [{Target.TargetDatabase}].[{Target.TargetSchema}].[{Target.TargetName}]";

    public RunState State
    {
        get => _state;
        set
        {
            if (!Set(ref _state, value)) return;
            Raise(nameof(IsRunning));
            Raise(nameof(Progress));
            Raise(nameof(IsFailed));
            Raise(nameof(IsFinished));
        }
    }

    public bool IsRunning => State == RunState.Running;

    public bool IsFailed => State is RunState.Failed or RunState.Cancelled;

    public bool IsFinished => State is RunState.Done or RunState.Failed or RunState.Cancelled;

    /// <summary>0 queued, 100 finished; indeterminate while running (no row count from FastTransfer yet).</summary>
    public double Progress => IsFinished ? 100 : 0;

    public string Status { get => _status; set => Set(ref _status, value); }

    public bool IsLogOpen { get => _isLogOpen; set => Set(ref _isLogOpen, value); }

    public string Log
    {
        get
        {
            lock (_log) return _log.ToString();
        }
    }

    public string? LogFile { get; set; }

    /// <summary>FastTransfer's totals, read from the lines of the log.</summary>
    public FastTransferTotals Totals { get; } = new();

    private readonly System.Diagnostics.Stopwatch _clock = new();

    /// <summary>From the start of this table (its creation included) to its end; zero for a table never started.</summary>
    public TimeSpan Elapsed => _clock.Elapsed;

    /// <summary>How it ended, set as soon as it ends (the properties shown follow on the UI thread); null before.</summary>
    public TableRestoreResult? Result { get; private set; }

    public void Start() => _clock.Restart();

    /// <summary>Stops the clock and keeps the result: rows from FastTransfer, else from the backup statistics.</summary>
    public TableRestoreResult End(RunState state, string? error = null)
    {
        _clock.Stop();
        Result = new TableRestoreResult
        {
            Source = $"{Target.Schema}.{Target.Name}",
            Target = $"[{Target.TargetDatabase}].[{Target.TargetSchema}].[{Target.TargetName}]",
            State = state switch { RunState.Done => TableRestoreState.Done, RunState.Failed => TableRestoreState.Failed, _ => TableRestoreState.Cancelled },
            // DataBytes is null when the driver gave no statistics: the row count is then unknown too.
            Rows = Totals.Rows ?? (Target.Table.DataBytes is null ? null : Target.Rows),
            DataBytes = Target.Table.DataBytes,
            Elapsed = Elapsed,
            Error = error,
        };
        return Result;
    }

    /// <summary>Thread-safe: FastTransfer's output arrives on pool threads; the UI is refreshed in batches.</summary>
    public void Append(string line)
    {
        Totals.Observe(line);
        lock (_log)
        {
            _log.AppendLine(RunLog.Stamp(line));
            if (_logDirty) return;
            _logDirty = true;
        }

        _dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() =>
        {
            lock (_log) _logDirty = false;
            Raise(nameof(Log));
        }));
    }
}

/// <summary>A line of a run log: FastRestore's own lines get the time; FastTransfer's already start with it.</summary>
internal static class RunLog
{
    private static readonly System.Text.RegularExpressions.Regex Timed = new(@"^\d{2}:\d{2}:\d{2}\b", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public static string Stamp(string line) =>
        Timed.IsMatch(line) ? line : DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " " + line;
}
