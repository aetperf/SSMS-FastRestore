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
using FastRestore.Core.Restore;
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

    public string Kind => Point.Kind switch
    {
        RestorePointKind.Log => "Log",
        RestorePointKind.Differential => "Differential",
        _ => Point.Set.IsCopyOnly ? "Full (copy-only)" : "Full",
    };

    /// <summary>● differential, ■ full, ▲ log.</summary>
    public string Symbol => Point.Kind switch
    {
        RestorePointKind.Log => "▲",
        RestorePointKind.Differential => "●",
        _ => "■",
    };

    public bool IsRestorable => Point.IsRestorable;

    public string Status => Point.Describe();

    public string Size => Point.Set.CompressedSize is long bytes ? $"{bytes / 1024d / 1024d:N0} MB" : string.Empty;

    public string Files => string.Join(Environment.NewLine, Point.Files);
}

public static class LogSupport
{
    /// <summary>Why "Apply log backups" cannot be ticked with an older FastTransfer.</summary>
    public static string Note =>
        $"Applying log backups needs FastTransfer {FastRestore.Core.FastTransfer.FastTransferInstallation.ApplyLogVersion} or later (ArpeMSBackup driver 0.8.1 or later).";

    /// <summary>
    /// What to do in FastRestore about a refusal of the driver when the log is applied; empty for any other error. The
    /// driver says what it cannot read as of the end of the log (a transaction still open there), in its own terms.
    /// </summary>
    public static string Hint(string? error, RestorePoint point) =>
        point.Kind == RestorePointKind.Log && error is not null && error.IndexOf("still open where the log read ends", StringComparison.Ordinal) >= 0
            ? " In FastRestore: choose a later log backup (the one that holds the end of this transaction), or a full or differential backup."
            : string.Empty;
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
    private string? _error;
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
    private string? _summaryText;

    public RestoreWizardViewModel(IRestoreBackend backend, ObjectExplorerNode node)
    {
        _backend = backend;
        _node = node;
        _targetSchema = node.Schema ?? "dbo";
        Target = new TargetSelectorViewModel(backend, _lifetime.Token);
        Picker.Reload = ReloadPointsAsync;
        Picker.SetLogSupport(backend.FastTransfer?.AppliesLog != false, LogSupport.Note);
        Target.Changed += (_, _) => UpdateTargetName();
        Target.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TargetSelectorViewModel.IsLoading)) RaiseNavigation();
        };
        Target.Changed += (_, _) =>
        {
            if (!Target.HasFilegroup(Filegroup)) Filegroup = TableStorage.DefaultFilegroup;
        };
        BackCommand = new RelayCommand(Back, () => CanGoBack);
        NextCommand = new RelayCommand(() => _ = NextAsync(), () => CanGoNext);
        CancelRunCommand = new RelayCommand(() => _run?.Cancel(), () => IsRunning);
        CopySummaryCommand = new RelayCommand(() => CopyText(_summaryText), () => Finished && _summaryText is not null);
        AboutCommand = new RelayCommand(() => ShowAbout?.Invoke(_backend.About()));
        OpenTrialCommand = new RelayCommand(() => Open(FastTransferInstallation.TrialUrl));
        OpenOptionsCommand = new RelayCommand(() => _backend.OpenOptions());
        CopyErrorCommand = new RelayCommand(() => CopyText(Error), () => !string.IsNullOrEmpty(Error));
        CopyScriptCommand = new RelayCommand(CopyScript, () => Ddl is not null && Command is not null);
        OpenLogCommand = new RelayCommand(() => { if (_logFile is not null) Open(_logFile); }, () => _logFile is not null && File.Exists(_logFile));
        Busy.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(BusyViewModel.IsActive)) return;
            Raise(nameof(IsBusy));
            RaiseNavigation();
        };
        Picker.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(RestorePointPickerViewModel.SelectedPoint)) return;
            Raise(nameof(SelectedPoint));
            RaiseNavigation();
            UpdateTargetName();
        };
    }

    public event EventHandler? CloseRequested;

    public RelayCommand BackCommand { get; }

    public RelayCommand NextCommand { get; }

    public RelayCommand CancelRunCommand { get; }

    /// <summary>Copies the summary of the run (markdown, for a ticket or a mail); the same text is in Output › FastRestore.</summary>
    public RelayCommand CopySummaryCommand { get; }

    /// <summary>Opens About SSMS FastRestore (set by the window: <see cref="ShowAbout"/>).</summary>
    public RelayCommand AboutCommand { get; }

    public Action<AboutInfo>? ShowAbout { get; set; }

    public RelayCommand OpenTrialCommand { get; }

    public RelayCommand OpenOptionsCommand { get; }

    public RelayCommand CopyScriptCommand { get; }

    public RelayCommand OpenLogCommand { get; }

    public RelayCommand CopyErrorCommand { get; }

    /// <summary>The table wizard has no error fixed in the options yet; for the shared footer.</summary>
    public bool NeedsOptions => false;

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

    /// <summary>The long operation in progress: text, then progress bar and Cancel after 5 s.</summary>
    public BusyViewModel Busy { get; } = new();

    public bool IsBusy => Busy.IsActive;

    public string? Error { get => _error; private set => Set(ref _error, value); }

    // ---- Restore point ----

    public RestorePointPickerViewModel Picker { get; } = new();

    public PointItem? SelectedPoint => Picker.SelectedPoint;

    // ---- Target ----

    /// <summary>The instance and database restored into (the source's by default).</summary>
    public TargetSelectorViewModel Target { get; }

    private RestoreTarget? _destination;
    private TargetState _nameState;
    private bool _overwrite;
    private string _filegroup = TableStorage.DefaultFilegroup;
    private string _compression = TableStorage.CompressionChoices[0];
    private TableCompression _effectiveCompression;
    private string? _storageNote;
    private string? _createSql;
    private string _batchSizeText = BulkBatch.Format(BulkBatch.Default);

    /// <summary>Rows per INSERT BULK sub-batch of the target driver (FastTransfer's --batchsize has no effect on adbc_mssql); 1,000,000 by default.</summary>
    public string BatchSizeText
    {
        get => _batchSizeText;
        set
        {
            if (value is null || !Set(ref _batchSizeText, value)) return;
            Raise(nameof(BatchSizeProblem));
            RaiseNavigation();
        }
    }

    public string? BatchSizeProblem
    {
        get
        {
            BulkBatch.Parse(BatchSizeText, out string? problem);
            return problem;
        }
    }

    /// <summary>The target name exists and was restored earlier by FastRestore: it may be overwritten.</summary>
    public bool CanOverwrite => _nameState == TargetState.ExistsFromFastRestore;

    /// <summary>Drop and recreate the table restored earlier (confirmed again before the restore).</summary>
    public bool Overwrite
    {
        get => _overwrite;
        set
        {
            if (value && !CanOverwrite) value = false;
            if (!Set(ref _overwrite, value)) return;
            ShowNameState();
        }
    }

    public IReadOnlyList<string> CompressionChoices => TableStorage.CompressionChoices;

    /// <summary>The filegroup of the restored table: the default one, or one of the target database.</summary>
    public string Filegroup
    {
        get => _filegroup;
        set
        {
            if (!string.IsNullOrWhiteSpace(value)) Set(ref _filegroup, value);
        }
    }

    /// <summary>None, ROW, PAGE or Columnstore (clustered columnstore index i0, created with the table, before the load).</summary>
    public string Compression
    {
        get => _compression;
        set
        {
            if (!string.IsNullOrWhiteSpace(value)) Set(ref _compression, value);
        }
    }

    /// <summary>Asks the user to confirm overwriting the table (<c>[db].[schema].[table]</c>); set by the window. Null: yes.</summary>
    public Func<IReadOnlyList<string>, bool>? ConfirmOverwrite { get; set; }

    public string TargetSchema
    {
        get => _targetSchema;
        set
        {
            // A combo box reloading its schemas pushes null for a moment: the schema chosen stays.
            if (string.IsNullOrWhiteSpace(value)) return;
            if (Set(ref _targetSchema, value!.Trim())) UpdateTargetName();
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

    public string? StorageText =>
        $"Storage: {(Filegroup == TableStorage.DefaultFilegroup ? "default filegroup" : "filegroup " + Filegroup)}, compression {TableStorage.Display(_effectiveCompression)}" +
        (_effectiveCompression == TableCompression.Columnstore ? " (clustered columnstore index i0, created with the table, before the load)" : string.Empty) +
        (_storageNote is null ? string.Empty : ". ⚠ " + _storageNote) +
        (BulkBatch.Parse(BatchSizeText, out _) is int rows ? $". Batches of {BulkBatch.Format(rows)} rows" +
            (_effectiveCompression == TableCompression.Columnstore && rows < BulkBatch.ColumnstoreCompressedMinimum
                ? $" ⚠ below {BulkBatch.Format(BulkBatch.ColumnstoreCompressedMinimum)} the rows go to the delta store" : string.Empty) : string.Empty) + ".";

    public string? SummaryText =>
        SelectedPoint is null || TargetName is null ? null :
        $"{SelectedPoint.Kind} backup of {SelectedPoint.Point.FinishDate:yyyy-MM-dd HH:mm:ss} → [{TargetSchema}].[{TargetName}] in {Target.Target}" +
        (_liveRows is long rows ? $" (live table: {rows:N0} rows, method {(rows >= FastTransferCommand.ParallelThreshold ? "Physical" : "None")})" : string.Empty);

    // ---- Run ----

    public string Log => _log.ToString();

    public bool IsRunning { get => _isRunning; private set { if (Set(ref _isRunning, value)) RaiseNavigation(); } }

    public bool Finished { get => _finished; private set { if (Set(ref _finished, value)) RaiseNavigation(); } }

    public string? RunStatus { get => _runStatus; private set => Set(ref _runStatus, value); }

    // ---- Navigation ----

    /// <summary>Back works at the end too: from the result to the target name, checked again.</summary>
    public bool CanGoBack => !IsBusy && !IsRunning && (Step is WizardStep.Target or WizardStep.Summary || (Step == WizardStep.Run && Finished));

    public bool CanGoNext => !IsBusy && !IsRunning && Step switch
    {
        WizardStep.Setup => false,
        WizardStep.RestorePoint => SelectedPoint?.IsRestorable == true,
        WizardStep.Target => NameIsFree && TargetName is not null && Target.Target is not null && !Target.IsLoading && BatchSizeProblem is null,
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
        await RunBusyAsync("Reading the backup history and checking the files...", async (ct, _) =>
        {
            Picker.Load(await _backend.LoadRestorePointsAsync(Picker.ApplyLogs, ct));
        });
    }

    /// <summary>"Apply log backups" ticked or not: the history is read again, with or without the log backups.</summary>
    private async Task ReloadPointsAsync(bool withLogs)
    {
        Error = null;
        await RunBusyAsync(withLogs ? "Reading the log backups and checking their files..." : "Reading the backup history and checking the files...", async (ct, _) =>
        {
            Picker.Load(await _backend.LoadRestorePointsAsync(withLogs, ct));
        });
        RaiseNavigation();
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
            WizardStep.Run => WizardStep.Target,
            _ => Step,
        };

        // From the result: the table just restored now exists; the name is checked again.
        if (Step == WizardStep.Target && Finished)
        {
            Finished = false;
            RunStatus = null;
            _log.Clear();
            Raise(nameof(Log));
            UpdateTargetName();
        }
    }

    private async Task NextAsync()
    {
        Error = null;
        switch (Step)
        {
            case WizardStep.RestorePoint:
                Step = WizardStep.Target;
                if (Target.Target is null) await Target.InitializeAsync();
                else UpdateTargetName();
                break;
            case WizardStep.Target:
                Step = WizardStep.Summary;
                await PrepareSummaryAsync();
                break;
            case WizardStep.Summary:
                if (Overwrite && ConfirmOverwrite?.Invoke(new[] { $"[{_destination?.Database}].[{TargetSchema}].[{TargetName}]" }) == false) break;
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

        if (Target.Target is not RestoreTarget target)
        {
            TargetName = null;
            NameStatus = Target.IsLoading ? "Connecting..." : "✖ Choose a database.";
            return;
        }

        if (string.IsNullOrWhiteSpace(TargetSchema) || (Target.Schemas.Count > 0 && !Target.HasSchema(TargetSchema)))
        {
            TargetName = null;
            NameStatus = string.IsNullOrWhiteSpace(TargetSchema) ? "✖ The schema is empty." : $"✖ No schema [{TargetSchema}] in {target.Database}: choose another schema.";
            return;
        }

        // An empty suffix is fine in another database or another schema: never the source table itself.
        TargetName = RestoreNaming.TargetName(_node.Table, Suffix, SelectedPoint.Point.FinishDate, out string? problem, allowEmptySuffix: true);
        if (TargetName is not null && RestoreNaming.IsSourceTable(Target.IsSource, _node.Schema ?? string.Empty, _node.Table, TargetSchema, TargetName))
        {
            TargetName = null;
            problem = RestoreNaming.SourceTableProblem;
        }

        if (TargetName is null)
        {
            NameStatus = "✖ " + problem;
            return;
        }

        NameStatus = "Checking...";
        var check = _nameCheck = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _ = CheckNameAsync(target, TargetSchema, TargetName, check.Token);
    }

    private async Task CheckNameAsync(RestoreTarget target, string schema, string name, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(300, cancellationToken);
            IReadOnlyList<ExistingObject> existing = await _backend.ExistingObjectsAsync(target, cancellationToken);
            if (cancellationToken.IsCancellationRequested) return;
            _nameState = RestoreTargets.StateOf(schema, name, existing);
            if (!CanOverwrite) Overwrite = false;
            Raise(nameof(CanOverwrite));
            ShowNameState();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested) NameStatus = "✖ Cannot check the name: " + ex.Message;
        }
    }

    /// <summary>The status of the target name; usable when free, or restored earlier by FastRestore and Overwrite ticked.</summary>
    private void ShowNameState()
    {
        if (TargetName is null) return;
        string full = $"[{TargetSchema}].[{TargetName}]";
        NameIsFree = _nameState == TargetState.Free || (_nameState == TargetState.ExistsFromFastRestore && Overwrite);
        NameStatus = _nameState switch
        {
            TargetState.Free => $"✔ {full} is free.",
            TargetState.ExistsFromFastRestore when Overwrite => $"⚠ {full} exists (restored earlier by FastRestore): it will be DROPPED and recreated.",
            TargetState.ExistsFromFastRestore => $"✖ {full} exists (restored earlier by FastRestore): tick Overwrite, or change the suffix.",
            _ => $"✖ {full} exists and was not created by FastRestore: change the suffix or the schema.",
        };
    }

    private async Task PrepareSummaryAsync()
    {
        Schema = null;
        Ddl = null;
        Command = null;
        Columns = Array.Empty<ColumnItem>();
        PointItem point = SelectedPoint!;
        _destination = Target.Target;
        bool completed = await RunBusyAsync("Reading the table definition from the backup (its first read indexes it: up to minutes for a large compressed one)...", async (ct, progress) =>
        {
            _liveRows = await _backend.LiveRowCountAsync(_node.Schema!, _node.Table!, ct);
            IReadOnlyList<LiveColumn> live = await _backend.LiveColumnsAsync(_node.Schema!, _node.Table!, ct);
            SchemaResult schema = await _backend.ReadBackupSchemaAsync(point.Point, _node.Schema!, _node.Table!, progress, ct);
            Schema = schema;
            if (!schema.Ok)
            {
                Error = schema.LogNotApplied ? schema.Error : "The backup could not be read: " + schema.Error + LogSupport.Hint(schema.Error, point.Point);
                return;
            }

            // Non-persisted computed columns are not in the backup: recreated from the live table.
            var stored = schema.Columns!.Select(c => new BackupColumn(c.Name, c.Type, c.Nullable)).ToList();
            _tableColumns = ComputedColumns.Merge(stored, live);
            Columns = _tableColumns.Select(c => new ColumnItem(c, live)).ToList();
            _sourceDescription = SourceDescription(point.Point);
            // Columnstore on columns that cannot be in one: PAGE instead, said in the summary.
            TableCompression chosen = TableStorage.ParseCompression(Compression);
            string? columnstoreProblem = chosen == TableCompression.Columnstore ? TableStorage.ColumnstoreProblem(_tableColumns) : null;
            _effectiveCompression = columnstoreProblem is null ? chosen : TableCompression.Page;
            _storageNote = columnstoreProblem is null ? null : columnstoreProblem + ": PAGE instead.";
            try
            {
                _createSql = TableDdl.CreateHeap(TargetSchema, TargetName!, _tableColumns, _sourceDescription, Filegroup, _effectiveCompression);
                Ddl = _createSql;
            }
            catch (NotSupportedException ex)
            {
                Error = ex.Message;
                return;
            }

            IReadOnlyList<string> arguments = FastTransferCommand.Arguments(Request(point.Point));
            Command = CommandLine.ToPowerShell(_backend.FastTransfer!.Executable, arguments);
        });
        if (!completed)
        {
            Step = WizardStep.Target;
            Error = "Cancelled: the backup was not read. It is indexed on its first read only; the next read opens it at once.";
        }

        Raise(nameof(SummaryText));
        Raise(nameof(StorageText));
        RaiseNavigation();
    }

    private FastTransferRequest Request(RestorePoint point) => new()
    {
        Point = point,
        SourceSchema = _node.Schema!,
        SourceTable = _node.Table!,
        TargetServer = _destination!.FastTransferServer,
        TargetDatabase = _destination.Database,
        TargetSchema = TargetSchema,
        TargetTable = TargetName!,
        LicensePath = _backend.FastTransfer!.LicensePath!,
        ExpectedRows = _liveRows,
        BulkBatchSize = BulkBatch.Parse(BatchSizeText, out _),
        KeepLogOut = Schema?.LogKeptOut == true,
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
        _logFile = Path.Combine(_backend.LogDirectory, FastTransferCommand.LogFileName(request));
        _summaryText = null;
        var totals = new FastTransferTotals();
        DateTime started = DateTime.Now;
        var clock = Stopwatch.StartNew();
        var result = new TableRestoreResult
        {
            Source = $"{_node.Schema}.{_node.Table}",
            Target = $"[{_destination!.Database}].[{schema}].[{table}]",
            State = TableRestoreState.Cancelled,
        };
        try
        {
            Append($"Restoring {_node.Schema}.{_node.Table} from the {point.Kind.ToLowerInvariant()} backup of {point.Point.FinishDate:yyyy-MM-dd HH:mm:ss} into [{schema}].[{table}].");
            CheckVersionRead(point.Point);
            if (Overwrite)
            {
                // DropCreated drops it only if it still carries FastRestore.Source: a table someone else created stays.
                Append($"Dropping [{schema}].[{table}], restored earlier by FastRestore.");
                await _backend.ExecuteSqlAsync(_destination!, TableDdl.DropCreated(schema, table), ct);
            }

            if (await _backend.ObjectExistsAsync(_destination!, schema, table, ct)) throw new InvalidOperationException($"[{schema}].[{table}] now exists: nothing was done.");

            Append("Creating the table...");
            await CreateTableAsync(schema, table, ct);
            created = true;

            Append($"Running FastTransfer (log: {_logFile})...");
            int exitCode = await _backend.RunFastTransferAsync(FastTransferCommand.Arguments(request), _logFile, line =>
            {
                totals.Observe(line);
                Append(line);
            }, ct);
            if (exitCode != 0) throw new InvalidOperationException($"FastTransfer failed (exit code {exitCode}).");

            created = false;
            clock.Stop();
            result.State = TableRestoreState.Done;
            result.Rows = totals.Rows;
            result.Elapsed = clock.Elapsed;
            string storage = _effectiveCompression == TableCompression.Columnstore ? " (clustered columnstore)" : string.Empty;
            string rows = result.Rows is long count ? $" · {count:N0} rows" : string.Empty;
            RunStatus = $"✔ [{schema}].[{table}] restored{storage}{rows} · {RestoreSummary.Timing(result)}.";
            Append(RunStatus);
        }
        catch (OperationCanceledException)
        {
            RunStatus = "Cancelled.";
            Append(RunStatus);
        }
        catch (Exception ex)
        {
            result.State = TableRestoreState.Failed;
            result.Error = ex.Message;
            RunStatus = "✖ " + ex.Message;
            Append(RunStatus);
        }
        finally
        {
            if (created)
            {
                try
                {
                    await _backend.ExecuteSqlAsync(_destination!, TableDdl.DropCreated(schema, table), CancellationToken.None);
                    Append($"[{schema}].[{table}], created by this restore, was dropped.");
                }
                catch (Exception ex)
                {
                    Append($"Could not drop [{schema}].[{table}]: {ex.Message}");
                }
            }

            clock.Stop();
            if (result.State != TableRestoreState.Done) result.Elapsed = clock.Elapsed;
            _summaryText = RestoreSummary.Markdown(
                $"FastRestore: {_node.Database}.{_node.Schema}.{_node.Table}, {point.Kind.ToLowerInvariant()} backup of {point.Point.FinishDate:yyyy-MM-dd HH:mm:ss}",
                new[]
                {
                    $"Source: {_backend.Source.Server} / {_node.Database}; backup files: {string.Join(", ", point.Point.Files)}",
                    $"Into: {_destination}",
                    $"Run: {started:yyyy-MM-dd HH:mm:ss} to {DateTime.Now:HH:mm:ss}; FastTransfer log: {_logFile}",
                },
                new[] { result },
                result.Elapsed);
            _backend.Report(_summaryText);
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
            await _backend.ExecuteSqlAsync(_destination!, _createSql!, ct);
            return;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && _effectiveCompression == TableCompression.Columnstore)
        {
            // The columnstore index is created with the table, before the load: if SQL Server refuses it, PAGE instead.
            Append($"The clustered columnstore index could not be created ({ex.Message}). Creating the table with PAGE compression.");
            _effectiveCompression = TableCompression.Page;
            Raise(nameof(StorageText));
        }

        try
        {
            await _backend.ExecuteSqlAsync(_destination!, TableDdl.CreateHeap(schema, table, _tableColumns, _sourceDescription, Filegroup, _effectiveCompression), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && _tableColumns.Any(c => c.IsComputed))
        {
            string names = string.Join(", ", _tableColumns.Where(c => c.IsComputed).Select(c => c.Name));
            Append($"The computed column(s) {names} could not be created ({ex.Message}). Creating the table without them.");
            await _backend.ExecuteSqlAsync(_destination!, TableDdl.CreateHeap(schema, table, ComputedColumns.StoredOnly(_tableColumns), _sourceDescription, Filegroup, _effectiveCompression), ct);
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

        string? problem = VersionCheck.Problem(read, point, Schema?.LogAppliedLsn);
        if (problem is not null) throw new InvalidOperationException(problem + " Nothing was done.");
        Append(point.Kind == RestorePointKind.Log
            ? $"Version read from the backup: {read}, with {point.LogCount} log backup(s) applied up to LSN {Schema?.LogAppliedLsn ?? "(not reported)"}."
            : $"Version read from the backup: {read}.");
    }
    private void Append(string line)
    {
        void Write()
        {
            _log.AppendLine(RunLog.Stamp(line));
            Raise(nameof(Log));
        }

        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess()) dispatcher.BeginInvoke((Action)Write);
        else Write();
    }

    /// <summary>Runs a long operation behind <see cref="Busy"/>; false when the user cancelled it, errors shown in <see cref="Error"/>.</summary>
    private async Task<bool> RunBusyAsync(string text, Func<CancellationToken, IProgress<IndexProgress>, Task> work)
    {
        try
        {
            return await Busy.RunAsync(text, work, _lifetime.Token);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            return true;
        }
    }
    private void CopyScript()
    {
        var script = new StringBuilder();
        script.AppendLine("# SSMS FastRestore: create the table, then load it with FastTransfer.");
        script.AppendLine("# 1. In SSMS, on " + _destination?.Server + ", database " + _destination?.Database + ":");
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

    private static void CopyText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        try
        {
            Clipboard.SetText(text);
        }
        catch (Exception)
        {
            // The clipboard can be held by another program: the text stays selectable (and the summary is in Output).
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
