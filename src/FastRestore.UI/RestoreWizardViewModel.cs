using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using FastRestore.Core;
using FastRestore.Core.Backups;
using FastRestore.Core.Engine;
using FastRestore.Core.FastTransfer;
using FastRestore.Core.Sql;

namespace FastRestore.UI;

public enum WizardStep
{
    Setup,
    RestorePoint,
    Target,
    Summary,
    Run,
}

/// <summary>One backup of the selected day, in the day's timeline.</summary>
public sealed class PointItem
{
    public PointItem(RestorePoint point) => Point = point;

    public RestorePoint Point { get; }

    public string Time => Point.FinishDate.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    public string Kind => Point.Kind == RestorePointKind.Differential ? "Differential" : Point.Set.IsCopyOnly ? "Full (copy-only)" : "Full";

    /// <summary>● differential, ■ full.</summary>
    public string Symbol => Point.Kind == RestorePointKind.Differential ? "●" : "■";

    public bool IsRestorable => Point.IsRestorable;

    public string Status => Point.Describe();

    public string Size => Point.Set.CompressedSize is long bytes ? $"{bytes / 1024d / 1024d:N0} MB" : string.Empty;

    public string Files => string.Join(Environment.NewLine, Point.Files);
}

/// <summary>A column of the restored table, in the summary.</summary>
public sealed class ColumnItem
{
    public ColumnItem(BackupColumn column, IReadOnlyList<LiveColumn> live)
    {
        Name = column.Name;
        if (column.IsComputed)
        {
            Type = "AS " + column.ComputedDefinition;
            Origin = "Computed, not stored in the backup: recreated from the live table";
            return;
        }

        Type = column.SqlType;
        Nullable = column.Nullable;
        bool persisted = live.Any(l => l.IsComputed && l.IsPersisted && string.Equals(l.Name, column.Name, StringComparison.OrdinalIgnoreCase));
        Origin = persisted ? "Persisted computed: its values from the backup, as a regular column" : "Backup";
    }

    public string Name { get; }

    public string Type { get; }

    public bool Nullable { get; }

    public string Origin { get; }
}

/// <summary>The restore wizard for one table (UC1): restore point, target name, summary, run.</summary>
public sealed class RestoreWizardViewModel : ObservableObject
{
    private readonly IRestoreBackend _backend;
    private readonly ObjectExplorerNode _node;
    private CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _nameCheck;
    private CancellationTokenSource? _run;

    private WizardStep _step;
    private string? _remoteWarning;
    private bool _isBusy;
    private string? _busyText;
    private string? _error;
    private IReadOnlyList<RestorePoint> _points = Array.Empty<RestorePoint>();
    private IReadOnlyDictionary<DateTime, RestoreDay> _days = new Dictionary<DateTime, RestoreDay>();
    private DateTime? _selectedDate;
    private DateTime _displayDate = DateTime.Today;
    private PointItem? _selectedPoint;
    private string _targetSchema;
    private string _suffix = RestoreNaming.DefaultSuffix;
    private string? _targetName;
    private string? _nameStatus;
    private bool _nameIsFree;
    private SchemaResult? _schema;
    private IReadOnlyList<BackupColumn> _tableColumns = Array.Empty<BackupColumn>();
    private IReadOnlyList<ColumnItem> _columns = Array.Empty<ColumnItem>();
    private string _sourceDescription = string.Empty;
    private string? _ddl;
    private string? _command;
    private long? _liveRows;
    private readonly StringBuilder _log = new();
    private bool _isRunning;
    private bool _finished;
    private string? _runStatus;
    private string? _logFile;

    public RestoreWizardViewModel(IRestoreBackend backend, ObjectExplorerNode node)
    {
        _backend = backend;
        _node = node;
        _targetSchema = node.Schema ?? "dbo";
        BackCommand = new RelayCommand(Back, () => CanGoBack);
        NextCommand = new RelayCommand(() => _ = NextAsync(), () => CanGoNext);
        CancelRunCommand = new RelayCommand(() => _run?.Cancel(), () => IsRunning);
        OpenTrialCommand = new RelayCommand(() => Open(FastTransferInstallation.TrialUrl));
        OpenOptionsCommand = new RelayCommand(() => _backend.OpenOptions());
        CopyScriptCommand = new RelayCommand(CopyScript, () => Ddl is not null && Command is not null);
        OpenLogCommand = new RelayCommand(() => { if (_logFile is not null) Open(_logFile); }, () => _logFile is not null && File.Exists(_logFile));
        DayPoints = new ObservableCollection<PointItem>();
    }

    public event EventHandler? CloseRequested;

    public RelayCommand BackCommand { get; }

    public RelayCommand NextCommand { get; }

    public RelayCommand CancelRunCommand { get; }

    public RelayCommand OpenTrialCommand { get; }

    public RelayCommand OpenOptionsCommand { get; }

    public RelayCommand CopyScriptCommand { get; }

    public RelayCommand OpenLogCommand { get; }

    public string Title => _node.Kind == NodeKind.Table ? $"Restore {_node.Schema}.{_node.Table} from backup" : $"Restore tables of {_node.Database} from backup";

    public string Source => _node.ToString();

    public string TrialUrl => FastTransferInstallation.TrialUrl;

    public WizardStep Step
    {
        get => _step;
        private set
        {
            if (Set(ref _step, value)) RaiseNavigation();
        }
    }

    public string? SetupProblem => _backend.SetupProblem;

    public string? RemoteWarning { get => _remoteWarning; private set => Set(ref _remoteWarning, value); }

    public bool IsBusy { get => _isBusy; private set { if (Set(ref _isBusy, value)) RaiseNavigation(); } }

    public string? BusyText { get => _busyText; private set => Set(ref _busyText, value); }

    public string? Error { get => _error; private set => Set(ref _error, value); }

    // ---- Restore point ----

    public IReadOnlyDictionary<DateTime, RestoreDay> Days { get => _days; private set => Set(ref _days, value); }

    public DateTime DisplayDate { get => _displayDate; set => Set(ref _displayDate, value); }

    public DateTime? FirstDay => Days.Count == 0 ? null : Days.Keys.Min();

    public DateTime? LastDay => Days.Count == 0 ? null : Days.Keys.Max();

    public string PointsSummary
    {
        get
        {
            int restorable = _points.Count(p => p.IsRestorable);
            if (_points.Count == 0) return "No full or differential backup of this database in msdb.";
            return $"{restorable} restorable point(s) out of {_points.Count} backup(s) in msdb. ■ full, ● differential.";
        }
    }

    /// <summary>The days without a restorable point, blacked out in the calendar.</summary>
    public IEnumerable<DateTime> UnrestorableDays
    {
        get
        {
            if (FirstDay is not DateTime first || LastDay is not DateTime last) yield break;
            for (DateTime d = first; d <= last; d = d.AddDays(1))
            {
                if (!Days.TryGetValue(d, out var day) || day.Mark == DayMark.None) yield return d;
            }
        }
    }

    public DateTime? SelectedDate
    {
        get => _selectedDate;
        set
        {
            if (!Set(ref _selectedDate, value)) return;
            DayPoints.Clear();
            RestoreDay? day = value is DateTime d && Days.TryGetValue(d.Date, out var found) ? found : null;
            if (day is not null)
            {
                foreach (RestorePoint p in day.Points) DayPoints.Add(new PointItem(p));
            }

            SelectedPoint = day?.Latest is null ? null : DayPoints.FirstOrDefault(i => i.Point == day.Latest);
        }
    }

    public ObservableCollection<PointItem> DayPoints { get; }

    public PointItem? SelectedPoint
    {
        get => _selectedPoint;
        set
        {
            if (Set(ref _selectedPoint, value))
            {
                RaiseNavigation();
                UpdateTargetName();
            }
        }
    }

    // ---- Target ----

    public string TargetServer => _backend.TargetServer;

    public string TargetDatabase => _backend.TargetDatabase;

    public string TargetSchema
    {
        get => _targetSchema;
        set
        {
            if (Set(ref _targetSchema, value?.Trim() ?? string.Empty)) UpdateTargetName();
        }
    }

    public string Suffix
    {
        get => _suffix;
        set
        {
            if (Set(ref _suffix, value?.Trim() ?? string.Empty)) UpdateTargetName();
        }
    }

    public string? TargetName { get => _targetName; private set => Set(ref _targetName, value); }

    public string? NameStatus { get => _nameStatus; private set => Set(ref _nameStatus, value); }

    public bool NameIsFree { get => _nameIsFree; private set { if (Set(ref _nameIsFree, value)) RaiseNavigation(); } }

    // ---- Summary ----

    public SchemaResult? Schema { get => _schema; private set => Set(ref _schema, value); }

    public IReadOnlyList<ColumnItem> Columns { get => _columns; private set => Set(ref _columns, value); }

    public string? Ddl { get => _ddl; private set => Set(ref _ddl, value); }

    public string? Command { get => _command; private set => Set(ref _command, value); }

    public string? SummaryText =>
        SelectedPoint is null || TargetName is null ? null :
        $"{SelectedPoint.Kind} backup of {SelectedPoint.Point.FinishDate:yyyy-MM-dd HH:mm:ss} → [{TargetSchema}].[{TargetName}] in {TargetDatabase}" +
        (_liveRows is long rows ? $" (live table: {rows:N0} rows, method {(rows >= FastTransferCommand.ParallelThreshold ? "Physical" : "None")})" : string.Empty);

    // ---- Run ----

    public string Log => _log.ToString();

    public bool IsRunning { get => _isRunning; private set { if (Set(ref _isRunning, value)) RaiseNavigation(); } }

    public bool Finished { get => _finished; private set { if (Set(ref _finished, value)) RaiseNavigation(); } }

    public string? RunStatus { get => _runStatus; private set => Set(ref _runStatus, value); }

    // ---- Navigation ----

    public bool CanGoBack => !IsBusy && !IsRunning && !Finished && Step is WizardStep.Target or WizardStep.Summary;

    public bool CanGoNext => !IsBusy && !IsRunning && Step switch
    {
        WizardStep.Setup => false,
        WizardStep.RestorePoint => SelectedPoint?.IsRestorable == true,
        WizardStep.Target => NameIsFree && TargetName is not null,
        WizardStep.Summary => Schema?.Ok == true && Ddl is not null && Command is not null,
        WizardStep.Run => Finished,
        _ => false,
    };

    public string NextText => Step switch
    {
        WizardStep.Summary => "Restore",
        WizardStep.Run => "Close",
        _ => "Next >",
    };

    /// <summary>Called when the window is shown.</summary>
    public async Task StartAsync()
    {
        _ = LoadRemoteWarningAsync();
        if (SetupProblem is not null)
        {
            Step = WizardStep.Setup;
            return;
        }

        Step = WizardStep.RestorePoint;
        await RunBusyAsync("Reading the backup history and checking the files...", async ct =>
        {
            _points = await _backend.LoadRestorePointsAsync(ct);
            Days = RestoreCalendar.ByDay(_points);
            Raise(nameof(FirstDay));
            Raise(nameof(LastDay));
            Raise(nameof(UnrestorableDays));
            Raise(nameof(PointsSummary));
            RestorePoint? latest = RestoreCalendar.MostRecent(_points);
            if (latest is not null)
            {
                DisplayDate = latest.FinishDate.Date;
                SelectedDate = latest.FinishDate.Date;
            }
        });
    }

    /// <summary>The window is closing: stop what runs.</summary>
    public void Shutdown()
    {
        _run?.Cancel();
        _lifetime.Cancel();
    }

    public bool CanClose => !IsRunning;

    private async Task LoadRemoteWarningAsync()
    {
        try
        {
            RemoteWarning = await _backend.GetRemoteWarningAsync(_lifetime.Token);
        }
        catch (Exception)
        {
            // Only a hint: the wizard works without it.
        }
    }

    private void Back()
    {
        Error = null;
        Step = Step switch
        {
            WizardStep.Target => WizardStep.RestorePoint,
            WizardStep.Summary => WizardStep.Target,
            _ => Step,
        };
    }

    private async Task NextAsync()
    {
        Error = null;
        switch (Step)
        {
            case WizardStep.RestorePoint:
                Step = WizardStep.Target;
                UpdateTargetName();
                break;
            case WizardStep.Target:
                Step = WizardStep.Summary;
                await PrepareSummaryAsync();
                break;
            case WizardStep.Summary:
                Step = WizardStep.Run;
                await RunAsync();
                break;
            case WizardStep.Run:
                CloseRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    private void UpdateTargetName()
    {
        _nameCheck?.Cancel();
        NameIsFree = false;
        if (SelectedPoint is null || _node.Table is null)
        {
            TargetName = null;
            NameStatus = null;
            return;
        }

        if (string.IsNullOrWhiteSpace(TargetSchema))
        {
            TargetName = null;
            NameStatus = "✖ The schema is empty.";
            return;
        }

        TargetName = RestoreNaming.TargetName(_node.Table, Suffix, SelectedPoint.Point.FinishDate, out string? problem);
        if (TargetName is null)
        {
            NameStatus = "✖ " + problem;
            return;
        }

        NameStatus = "Checking...";
        var check = _nameCheck = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _ = CheckNameAsync(TargetSchema, TargetName, check.Token);
    }

    private async Task CheckNameAsync(string schema, string name, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(300, cancellationToken);
            bool exists = await _backend.ObjectExistsAsync(schema, name, cancellationToken);
            if (cancellationToken.IsCancellationRequested) return;
            NameIsFree = !exists;
            NameStatus = exists ? $"✖ [{schema}].[{name}] already exists: choose another suffix." : $"✔ [{schema}].[{name}] is free.";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested) NameStatus = "✖ Cannot check the name: " + ex.Message;
        }
    }

    private async Task PrepareSummaryAsync()
    {
        Schema = null;
        Ddl = null;
        Command = null;
        Columns = Array.Empty<ColumnItem>();
        PointItem point = SelectedPoint!;
        await RunBusyAsync("Reading the table definition from the backup (the first read of a large compressed backup can take minutes)...", async ct =>
        {
            _liveRows = await _backend.LiveRowCountAsync(_node.Schema!, _node.Table!, ct);
            IReadOnlyList<LiveColumn> live = await _backend.LiveColumnsAsync(_node.Schema!, _node.Table!, ct);
            SchemaResult schema = await _backend.ReadBackupSchemaAsync(point.Point, _node.Schema!, _node.Table!, ct);
            Schema = schema;
            if (!schema.Ok)
            {
                Error = "The backup could not be read: " + schema.Error;
                return;
            }

            // Non-persisted computed columns are not in the backup: recreated from the live table.
            var stored = schema.Columns!.Select(c => new BackupColumn(c.Name, c.Type, c.Nullable)).ToList();
            _tableColumns = ComputedColumns.Merge(stored, live);
            Columns = _tableColumns.Select(c => new ColumnItem(c, live)).ToList();
            _sourceDescription = SourceDescription(point.Point);
            try
            {
                Ddl = TableDdl.CreateHeap(TargetSchema, TargetName!, _tableColumns, _sourceDescription);
            }
            catch (NotSupportedException ex)
            {
                Error = ex.Message;
                return;
            }

            IReadOnlyList<string> arguments = FastTransferCommand.Arguments(Request(point.Point));
            Command = CommandLine.ToPowerShell(_backend.FastTransfer!.Executable, arguments);
        });
        Raise(nameof(SummaryText));
        RaiseNavigation();
    }

    private FastTransferRequest Request(RestorePoint point) => new()
    {
        Point = point,
        SourceSchema = _node.Schema!,
        SourceTable = _node.Table!,
        TargetServer = _backend.TargetServer,
        TargetDatabase = _backend.TargetDatabase,
        TargetSchema = TargetSchema,
        TargetTable = TargetName!,
        LicensePath = _backend.FastTransfer!.LicensePath!,
        ExpectedRows = _liveRows,
    };

    private string SourceDescription(RestorePoint point) =>
        $"Restored by SSMS FastRestore on {DateTime.Now:yyyy-MM-dd HH:mm:ss} by {Environment.UserDomainName}\\{Environment.UserName}" +
        $" from {_node.Database}.{_node.Schema}.{_node.Table}, {point.Kind.ToString().ToLowerInvariant()} backup of {point.FinishDate:yyyy-MM-dd HH:mm:ss}: " +
        string.Join("; ", point.Files);

    private async Task RunAsync()
    {
        PointItem point = SelectedPoint!;
        string schema = TargetSchema;
        string table = TargetName!;
        FastTransferRequest request = Request(point.Point);
        _run = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        CancellationToken ct = _run.Token;
        IsRunning = true;
        bool created = false;
        _logFile = Path.Combine(_backend.LogDirectory, $"{FastTransferCommand.RunId(request)}_{DateTime.Now:yyyyMMddHHmmss}.log");
        try
        {
            Append($"Restoring {_node.Schema}.{_node.Table} from the {point.Kind.ToLowerInvariant()} backup of {point.Point.FinishDate:yyyy-MM-dd HH:mm:ss} into [{schema}].[{table}].");
            if (await _backend.ObjectExistsAsync(schema, table, ct)) throw new InvalidOperationException($"[{schema}].[{table}] now exists: nothing was done.");

            CheckVersionRead(point.Point);

            Append("Creating the table...");
            await CreateTableAsync(schema, table, ct);
            created = true;

            Append($"Running FastTransfer (log: {_logFile})...");
            int exitCode = await _backend.RunFastTransferAsync(FastTransferCommand.Arguments(request), _logFile, Append, ct);
            if (exitCode != 0) throw new InvalidOperationException($"FastTransfer failed (exit code {exitCode}).");

            RunStatus = $"✔ [{schema}].[{table}] restored.";
            Append(RunStatus);
            created = false;
        }
        catch (OperationCanceledException)
        {
            RunStatus = "Cancelled.";
            Append(RunStatus);
        }
        catch (Exception ex)
        {
            RunStatus = "✖ " + ex.Message;
            Append(RunStatus);
        }
        finally
        {
            if (created)
            {
                try
                {
                    await _backend.ExecuteSqlAsync(TableDdl.DropCreated(schema, table), CancellationToken.None);
                    Append($"[{schema}].[{table}], created by this restore, was dropped.");
                }
                catch (Exception ex)
                {
                    Append($"Could not drop [{schema}].[{table}]: {ex.Message}");
                }
            }

            IsRunning = false;
            Finished = true;
        }
    }

    /// <summary>
    /// Creates the table; when a computed column recreated from the live table cannot be created (it uses a column the
    /// backup does not hold...), creates it without the computed columns and says so.
    /// </summary>
    private async Task CreateTableAsync(string schema, string table, CancellationToken ct)
    {
        try
        {
            await _backend.ExecuteSqlAsync(Ddl!, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && _tableColumns.Any(c => c.IsComputed))
        {
            string names = string.Join(", ", _tableColumns.Where(c => c.IsComputed).Select(c => c.Name));
            Append($"The computed column(s) {names} could not be created ({ex.Message}). Creating the table without them.");
            await _backend.ExecuteSqlAsync(TableDdl.CreateHeap(schema, table, ComputedColumns.StoredOnly(_tableColumns), _sourceDescription), ct);
        }
    }

    /// <summary>The version the engine read must be the point chosen, when the driver says which one it read.</summary>
    private void CheckVersionRead(RestorePoint point)
    {
        string? read = Schema?.BackupFinishDate;
        if (read is null)
        {
            Append("The backup driver did not report the version it read: relying on the files given.");
            return;
        }

        if (DateTime.TryParse(read, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out DateTime finish)
            && Math.Abs((finish - point.FinishDate).TotalMinutes) > 2
            && Math.Abs((finish.ToLocalTime() - point.FinishDate).TotalMinutes) > 2)
        {
            throw new InvalidOperationException($"The backup files hold the version of {read}, not the one chosen ({point.FinishDate:yyyy-MM-dd HH:mm:ss}): nothing was done.");
        }

        Append($"Version read from the backup: {read}.");
    }

    private void Append(string line)
    {
        void Write()
        {
            _log.AppendLine($"{DateTime.Now:HH:mm:ss} {line}");
            Raise(nameof(Log));
        }

        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess()) dispatcher.BeginInvoke((Action)Write);
        else Write();
    }

    private async Task RunBusyAsync(string text, Func<CancellationToken, Task> work)
    {
        IsBusy = true;
        BusyText = text;
        try
        {
            await work(_lifetime.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
            BusyText = null;
        }
    }

    private void CopyScript()
    {
        var script = new StringBuilder();
        script.AppendLine("# SSMS FastRestore: create the table, then load it with FastTransfer.");
        script.AppendLine("# 1. In SSMS, on " + TargetServer + ", database " + TargetDatabase + ":");
        foreach (string line in Ddl!.Split('\n')) script.AppendLine("#   " + line.TrimEnd('\r'));
        script.AppendLine("# 2. Then:");
        script.AppendLine(Command);
        Clipboard.SetText(script.ToString());
    }

    private static void Open(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception)
        {
            // Nothing to do: the link is also shown as text.
        }
    }

    private void RaiseNavigation()
    {
        Raise(nameof(CanGoBack));
        Raise(nameof(CanGoNext));
        Raise(nameof(NextText));
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }
}
