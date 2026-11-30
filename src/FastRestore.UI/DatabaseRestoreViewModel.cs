using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Data;
using System.Windows.Threading;
using FastRestore.Core;
using FastRestore.Core.Backups;
using FastRestore.Core.Engine;
using FastRestore.Core.FastTransfer;
using FastRestore.Core.Restore;
using FastRestore.Core.Sql;

namespace FastRestore.UI;

public enum DatabaseStep
{
    Setup,

    /// <summary>The Databases folder: the backup files the user picks (FastRestore Tables from BackupSet...).</summary>
    BackupFiles,
    RestorePoint,
    Tables,
    Targets,
    Run,
}

/// <summary>A backup file read (a stripe of the full or of the differential), in the panel of the header card.</summary>
public sealed class BackupFileItem
{
    public BackupFileItem(string path, string kind, long? size)
    {
        Name = System.IO.Path.GetFileName(path);
        Directory = System.IO.Path.GetDirectoryName(path) ?? string.Empty;
        Path = path;
        Kind = kind;
        Size = size is long bytes ? Sizes.Bytes(bytes) : string.Empty;
    }

    public string Name { get; }

    public string Directory { get; }

    public string Path { get; }

    /// <summary>"full", "full · part 2 of 3", "differential", "full + differential" (one file holding both).</summary>
    public string Kind { get; }

    public string Size { get; }

    /// <summary>The files of a point, full first, then those of the differential not already listed.</summary>
    public static IEnumerable<BackupFileItem> Of(RestorePoint point)
    {
        bool differential = point.DifferentialFiles.Count > 0;
        IReadOnlyList<string> full = point.FullFiles;
        for (int i = 0; i < full.Count; i++)
        {
            bool shared = differential && point.DifferentialFiles.Contains(full[i], StringComparer.OrdinalIgnoreCase);
            string kind = (full.Count > 1 ? $"full · part {i + 1} of {full.Count}" : "full") + (shared ? " + differential" : string.Empty);
            yield return new BackupFileItem(full[i], kind, SizeOf(point, full[i]));
        }

        List<string> own = point.DifferentialFiles.Where(f => !full.Contains(f, StringComparer.OrdinalIgnoreCase)).ToList();
        if (differential)
        {
            for (int i = 0; i < own.Count; i++)
                yield return new BackupFileItem(own[i], own.Count > 1 ? $"differential · part {i + 1} of {own.Count}" : "differential", SizeOf(point, own[i]));
        }

        // Log backups applied: their files, in the order they are applied (those not listed above).
        foreach (string file in point.LogFiles.Where(f => !full.Contains(f, StringComparer.OrdinalIgnoreCase) && !own.Contains(f, StringComparer.OrdinalIgnoreCase)))
            yield return new BackupFileItem(file, "log", SizeOf(point, file));
    }

    private static long? SizeOf(RestorePoint point, string file) => point.FileSizes.TryGetValue(file, out long size) ? size : null;
}

/// <summary>A database file of the backup, in the panel of the header card.</summary>
public sealed class DatabaseFileItem
{
    public DatabaseFileItem(DatabaseFileRecord file)
    {
        Name = file.LogicalName;
        // A file of the database, not a backup: every backup (differential included) lists the log file too.
        Kind = file.IsLog ? "transaction log file" : "data file" + (string.IsNullOrEmpty(file.FileGroup) ? string.Empty : " · " + file.FileGroup);
        Path = file.PhysicalName;
        Size = Sizes.Bytes(file.FileSize);
        InBackup = Sizes.Bytes(file.BackupSize) + " in backup";
        IsLog = file.IsLog;
    }

    public string Name { get; }

    public string Kind { get; }

    public string Path { get; }

    public string Size { get; }

    public string InBackup { get; }

    public bool IsLog { get; }
}

/// <summary>
/// The restore of tables from a database node (UC2): restore point, the tables of the backup, their target names,
/// then the restores, several at a time.
/// </summary>
public sealed class DatabaseRestoreViewModel : ObservableObject
{
    public const int DefaultParallelTables = 4;

    private readonly IRestoreBackend _backend;

    /// <summary>The database node; for backup files picked (the Databases folder), its database once chosen.</summary>
    private ObjectExplorerNode _node;
    private BackupFileSets? _fileSets; /* the sets of the files picked, read */
    private string? _selectedBackupDatabase;
    private string? _filesProblems;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _run;
    private IReadOnlyList<ExistingObject> _existing = Array.Empty<ExistingObject>();
    private string _defaultSchema = KeepSourceSchema;
    private string _defaultFilegroup = TableStorage.DefaultFilegroup;
    private string _defaultCompression = TableStorage.CompressionChoices[0];
    private string _defaultBatchSize = BulkBatch.Format(BulkBatch.Default);

    /// <summary>The default schema choice that keeps each table in its source schema.</summary>
    public const string KeepSourceSchema = "(keep the source schema)";
    private DatabaseStep _step;
    private string? _error;
    private bool _needsOptions;
    private string? _tablesWarning;
    private string? _remoteWarning;
    private TablesResult? _tables;
    private RestorePoint? _loadedPoint;
    private string _search = string.Empty;
    private TableItem? _selectedTable;
    private string _suffix = RestoreNaming.DefaultSuffix;
    private string _parallelText = DefaultParallelTables.ToString(CultureInfo.InvariantCulture);
    private string? _suffixProblem;
    private bool _isRunning;
    private bool _finished;
    private string? _runSummary;
    private bool _showFiles;
    private readonly Stopwatch _runClock = new();
    private DispatcherTimer? _runTimer;
    private string? _summaryText;

    public DatabaseRestoreViewModel(IRestoreBackend backend, ObjectExplorerNode node)
    {
        _backend = backend;
        _node = node;
        Picker.Reload = ReloadPointsAsync;
        Picker.SetLogSupport(backend.FastTransfer?.AppliesLog != false, LogSupport.Note);
        TablesView = CollectionViewSource.GetDefaultView(Tables);
        TablesView.Filter = o => o is TableItem t && Matches(t);

        BackCommand = new RelayCommand(Back, () => CanGoBack);
        NextCommand = new RelayCommand(() => _ = NextAsync(), () => CanGoNext);
        SelectVisibleCommand = new RelayCommand(() => SetPicked(VisibleTables(), true));
        SelectNoneCommand = new RelayCommand(() => SetPicked(Tables, false));
        TogglePickAllCommand = new RelayCommand(() => SetPicked(VisibleTables(), !AllVisiblePicked));
        ToggleOverwriteAllCommand = new RelayCommand(ToggleOverwriteAll);
        RestoreCommand = new RelayCommand(() => _ = GoToTargetsAsync(), () => PickedCount > 0 && !IsBusy && VersionProblem is null);
        CancelRunCommand = new RelayCommand(() => _run?.Cancel(), () => IsRunning);
        CopySummaryCommand = new RelayCommand(() => Copy(_summaryText), () => Finished && _summaryText is not null);
        AboutCommand = new RelayCommand(() => ShowAbout?.Invoke(_backend.About()));
        OpenTrialCommand = new RelayCommand(() => Open(FastTransferInstallation.TrialUrl));
        OpenOptionsCommand = new RelayCommand(() => _backend.OpenOptions());
        CopyErrorCommand = new RelayCommand(() => Copy(Error), () => !string.IsNullOrEmpty(Error));
        CopyWarningCommand = new RelayCommand(() => Copy(TablesWarning), () => !string.IsNullOrEmpty(TablesWarning));
        AddFilesCommand = new RelayCommand(AddFiles, () => !IsBusy);
        RemoveFileCommand = new RelayCommand(RemoveFile, () => !IsBusy && SelectedBackupFile is not null);
        ClearFilesCommand = new RelayCommand(ClearFiles, () => !IsBusy && BackupFilePaths.Count > 0);
        Picker.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RestorePointPickerViewModel.SelectedPoint)) RaiseNavigation();
        };
        Target = new TargetSelectorViewModel(backend, _lifetime.Token);
        Target.Changed += (_, _) =>
        {
            Raise(nameof(DefaultSchemaChoices));

            // Another database may not have the filegroups chosen: back to its default filegroup.
            if (!Target.HasFilegroup(_defaultFilegroup)) DefaultFilegroup = TableStorage.DefaultFilegroup;
            foreach (TargetItem row in Targets.Where(r => !Target.HasFilegroup(r.Filegroup))) row.Filegroup = TableStorage.DefaultFilegroup;
            _ = RefreshTargetsAsync();
        };
        Target.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TargetSelectorViewModel.IsLoading)) RaiseNavigation();
        };
        Busy.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(BusyViewModel.IsActive)) return;
            Raise(nameof(IsBusy));
            RaiseNavigation();
        };
    }

    public event EventHandler? CloseRequested;

    public RelayCommand BackCommand { get; }
    public RelayCommand NextCommand { get; }
    public RelayCommand SelectVisibleCommand { get; }
    public RelayCommand SelectNoneCommand { get; }
    public RelayCommand TogglePickAllCommand { get; }
    public RelayCommand ToggleOverwriteAllCommand { get; }
    public RelayCommand RestoreCommand { get; }
    public RelayCommand CancelRunCommand { get; }

    /// <summary>Copies the summary of the run (markdown, for a ticket or a mail); the same text is in Output › FastRestore.</summary>
    public RelayCommand CopySummaryCommand { get; }

    /// <summary>Opens About SSMS FastRestore (set by the window: <see cref="ShowAbout"/>).</summary>
    public RelayCommand AboutCommand { get; }

    public Action<FastRestore.Core.AboutInfo>? ShowAbout { get; set; }
    public RelayCommand OpenTrialCommand { get; }
    public RelayCommand OpenOptionsCommand { get; }

    public string Title => !FromFiles ? $"Restore tables of {_node.Database} from backup"
        : _node.Database is null ? "Restore tables from backup files"
        : $"Restore tables of {_node.Database} from backup files";

    public string Source => _node.ToString();

    // ---- Backup files the user picks (the Databases folder) ----

    /// <summary>Opened on the Databases folder: the backups are files the user picks, not the history of msdb.</summary>
    public bool FromFiles => _node.Kind == NodeKind.Databases;

    public RelayCommand AddFilesCommand { get; }
    public RelayCommand RemoveFileCommand { get; }
    public RelayCommand ClearFilesCommand { get; }

    /// <summary>Asks the user for backup files (the window: the Windows dialog or the SQL Server browser); null when cancelled.</summary>
    public Func<IReadOnlyList<string>?>? PickFiles { get; set; }

    /// <summary>The option: where the files are picked.</summary>
    public BackupFileBrowser FileBrowser => _backend.FileBrowser;

    /// <summary>A browser of the SQL Server's disks, for <see cref="PickFiles"/>.</summary>
    public ServerFileBrowserViewModel NewServerBrowser() => new(_backend, _lifetime.Token);

    public ObservableCollection<string> BackupFilePaths { get; } = new();

    private string? _selectedBackupFile;

    public string? SelectedBackupFile
    {
        get => _selectedBackupFile;
        set
        {
            if (Set(ref _selectedBackupFile, value)) System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>The databases with a full or a differential backup in the files read: one to choose when there are several.</summary>
    public ObservableCollection<string> BackupDatabases { get; } = new();

    public bool ShowBackupDatabases => BackupDatabases.Count > 1;

    public string? SelectedBackupDatabase
    {
        get => _selectedBackupDatabase;
        set
        {
            if (Set(ref _selectedBackupDatabase, value)) RaiseNavigation();
        }
    }

    /// <summary>Files that cannot be read (no backup, a backup striped over files not all given), one per line.</summary>
    public string? FilesProblems { get => _filesProblems; private set => Set(ref _filesProblems, value); }

    private void AddFiles()
    {
        IReadOnlyList<string>? picked = PickFiles?.Invoke();
        if (picked is null) return;
        foreach (string path in picked)
            if (!BackupFilePaths.Contains(path, StringComparer.OrdinalIgnoreCase)) BackupFilePaths.Add(path);
        FilesChanged();
    }

    private void RemoveFile()
    {
        if (SelectedBackupFile is string path) BackupFilePaths.Remove(path);
        FilesChanged();
    }

    private void ClearFiles()
    {
        BackupFilePaths.Clear();
        FilesChanged();
    }

    /// <summary>Other files: read them again on Next.</summary>
    private void FilesChanged()
    {
        _fileSets = null;
        BackupDatabases.Clear();
        SelectedBackupDatabase = null;
        FilesProblems = null;
        Error = null;
        Raise(nameof(ShowBackupDatabases));
        RaiseNavigation();
    }

    /// <summary>
    /// Next on the files: their backup sets read by the driver (a first read indexes them), the database chosen (asked when
    /// there are several), its restore points planned as from msdb's history.
    /// </summary>
    private async Task ReadBackupFilesAsync()
    {
        if (_fileSets is null)
        {
            BackupFileSets? read = null;
            List<string> files = BackupFilePaths.ToList();
            bool completed = await RunBusyAsync("Reading the backup files (a first read indexes them: up to minutes for a large compressed backup)...", async (ct, progress) =>
            {
                SetsResult result = await _backend.ListBackupSetsAsync(files, progress, ct);
                if (!result.Ok)
                {
                    NeedsOptions = result.NeedsNewerDriver;
                    Error = result.Error;
                    return;
                }

                // the sizes and the compression of the backups, from their files (the driver does not tell them)
                IReadOnlyList<BackupSetRow> rows = result.Sets ?? (IReadOnlyList<BackupSetRow>)Array.Empty<BackupSetRow>();
                read = await Task.Run(() => BackupFileSets.From(rows, _backend.FileState, BackupFileSets.IsCompressedFile), ct);
            });
            if (!completed || read is null) return;
            _fileSets = read;
            RaiseNavigation();
            List<string> notes = read.Problems.ToList();
            if (read.LogBackupsNote is string logs && !Picker.ApplyLogs) notes.Add(logs);
            FilesProblems = notes.Count > 0 ? string.Join(Environment.NewLine, notes) : null;
            BackupDatabases.Clear();
            foreach (string database in read.Databases) BackupDatabases.Add(database);
            Raise(nameof(ShowBackupDatabases));
            if (BackupDatabases.Count == 0)
            {
                Error = "No full or differential database backup in these files.";
                return;
            }

            // several databases: the user chooses, then Next again
            SelectedBackupDatabase = BackupDatabases.Count == 1 ? BackupDatabases[0] : null;
            if (SelectedBackupDatabase is null) return;
        }

        if (SelectedBackupDatabase is not string chosen) return;
        _node = _node.WithDatabase(chosen);
        _backend.UseSourceDatabase(chosen);
        Raise(nameof(Title));
        Raise(nameof(Source));
        Raise(nameof(DatabaseName));
        Picker.Load(RestorePointPlanner.Plan(_fileSets.Sets, _fileSets.Families, _backend.FileState, chosen, null, withLogs: Picker.ApplyLogs), "the files");
        Step = DatabaseStep.RestorePoint;
    }

    public string DatabaseName => _node.Database ?? string.Empty;

    public string? SetupProblem => _backend.SetupProblem;

    public DatabaseStep Step { get => _step; private set { if (Set(ref _step, value)) RaiseNavigation(); } }

    /// <summary>The long operation in progress: text, then progress bar and Cancel after 5 s.</summary>
    public BusyViewModel Busy { get; } = new();

    public bool IsBusy => Busy.IsActive;

    public string? Error { get => _error; private set => Set(ref _error, value); }

    /// <summary>The error is fixed in the FastRestore options (a FastTransfer whose driver has no catalog...).</summary>
    public bool NeedsOptions { get => _needsOptions; private set => Set(ref _needsOptions, value); }

    /// <summary>A warning about the tables listed (statistics missing...).</summary>
    public string? TablesWarning { get => _tablesWarning; private set => Set(ref _tablesWarning, value); }

    public RelayCommand CopyErrorCommand { get; }

    public RelayCommand CopyWarningCommand { get; }

    public string? RemoteWarning { get => _remoteWarning; private set => Set(ref _remoteWarning, value); }

    public RestorePointPickerViewModel Picker { get; } = new();

    private RestorePoint? Point => Picker.SelectedPoint?.Point;

    // ---- Header card ----

    public string BackupBadge => Point is null ? string.Empty : Point.Kind switch
    {
        RestorePointKind.Log => $"Log backup ({Point.LogCount} applied to the {(Point.Base?.Kind == RestorePointKind.Differential ? "differential" : "full")} of {Point.Base?.FinishDate.ToString("g", CultureInfo.CurrentCulture)})",
        RestorePointKind.Differential => "Differential backup (with its full)",
        _ => Point.Set.IsCopyOnly ? "Full backup · copy-only" : "Full backup",
    };

    /// <summary>The backup files read (full, then differential), in the panel of the header card.</summary>
    public ObservableCollection<BackupFileItem> BackupFiles { get; } = new();

    /// <summary>The panel of the backup and database files, folded at each opening of the window.</summary>
    public bool ShowFiles { get => _showFiles; set => Set(ref _showFiles, value); }


    public string BackupServer => Point?.Set.ServerName ?? string.Empty;

    public string BackupVersion => Point?.Set.SoftwareVersion is string v ? SqlServerVersions.Describe(v) : string.Empty;

    public string BackupType => Point is null ? string.Empty : Point.Kind == RestorePointKind.Log ? "Log" : Point.Kind == RestorePointKind.Differential ? "Differential" : "Full";

    /// <summary>The size of the full, plus the size of the differential for a differential point.</summary>
    public string BackupSize
    {
        get
        {
            if (Point is null) return string.Empty;
            string Size(BackupSetRecord? set) => set?.CompressedSize is long size ? Sizes.Bytes(size) : "?";
            string Of(RestorePoint point) => point.Kind == RestorePointKind.Differential
                ? $"{Size(point.BaseFull)} (full) + {Size(point.Set)} (diff)"
                : Size(point.Set);
            if (Point.Kind != RestorePointKind.Log) return Of(Point);
            long logs = Point.LogSets.Sum(l => l.CompressedSize ?? 0);
            return (Point.Base is null ? "?" : Of(Point.Base)) + $" + {Sizes.Bytes(logs)} ({Point.LogCount} log)";
        }
    }

    public string BackupStarted => Point?.Set.StartDate?.ToString("g", CultureInfo.CurrentCulture) ?? string.Empty;

    public string BackupFinished =>
        Point is null ? string.Empty :
        Point.FinishDate.ToString("g", CultureInfo.CurrentCulture) +
        (Point.Set.StartDate is DateTime start ? $"  ({Duration(Point.FinishDate - start)})" : string.Empty);

    public string BackupCompressed => Point is null ? string.Empty : Point.Set.IsCompressed ? "Yes" : "No";

    public string BackupCopyOnly => Point is null ? string.Empty : Point.Set.IsCopyOnly ? "Yes" : "No";

    public ObservableCollection<DatabaseFileItem> DatabaseFiles { get; } = new();

    /// <summary>The version the driver read differs from the point chosen: nothing may be restored.</summary>
    public string? VersionProblem { get; private set; }

    // ---- Tables ----

    public ObservableCollection<TableItem> Tables { get; } = new();

    public ICollectionView TablesView { get; }

    public string Search
    {
        get => _search;
        set
        {
            if (!Set(ref _search, value ?? string.Empty)) return;
            TablesView.Refresh();
            Raise(nameof(AllVisiblePicked));
        }
    }

    public TableItem? SelectedTable { get => _selectedTable; set => Set(ref _selectedTable, value); }

    public int PickedCount => Tables.Count(t => t.IsPicked);

    public string PickedBadge => $"{PickedCount} of {Tables.Count} picked";

    public string PickedTotals
    {
        get
        {
            var picked = Tables.Where(t => t.IsPicked).ToList();
            return $"{FormatRows(picked.Sum(t => t.Rows))} rows · {Sizes.Pages(picked.Sum(t => t.Table.DataPages))} of data";
        }
    }

    /// <summary>The header check box: ticked when every visible restorable table is picked.</summary>
    public bool AllVisiblePicked
    {
        get
        {
            var visible = VisibleTables().Where(t => t.CanRestore).ToList();
            return visible.Count > 0 && visible.All(t => t.IsPicked);
        }
    }

    // ---- Targets ----

    public ObservableCollection<TargetItem> Targets { get; } = new();

    /// <summary>The instance and database restored into (the source's by default).</summary>
    public TargetSelectorViewModel Target { get; }

    public IEnumerable<string> DefaultSchemaChoices => new[] { KeepSourceSchema }.Concat(Target.Schemas);

    public IReadOnlyList<string> CompressionChoices => TableStorage.CompressionChoices;

    /// <summary>Applied to every table: the default filegroup of the target database, or one of its filegroups.</summary>
    public string DefaultFilegroup
    {
        get => _defaultFilegroup;
        set
        {
            if (string.IsNullOrEmpty(value) || !Set(ref _defaultFilegroup, value)) return;
            foreach (TargetItem target in Targets) target.Filegroup = value;
        }
    }

    /// <summary>Applied to every table: None, ROW, PAGE or Columnstore (PAGE for the tables that cannot be columnstore).</summary>
    public string DefaultCompression
    {
        get => _defaultCompression;
        set
        {
            if (string.IsNullOrEmpty(value) || !Set(ref _defaultCompression, value)) return;
            foreach (TargetItem target in Targets) target.Compression = value;
        }
    }

    /// <summary>
    /// Applied to every table: rows per INSERT BULK sub-batch of the target driver (FastTransfer's --batchsize has no
    /// effect on an adbc_mssql target). 1,000,000 by default.
    /// </summary>
    public string DefaultBatchSize
    {
        get => _defaultBatchSize;
        set
        {
            if (value is null || !Set(ref _defaultBatchSize, value)) return;
            foreach (TargetItem target in Targets) target.BatchSizeText = value;
        }
    }

    /// <summary>Asks the user to confirm overwriting these tables (<c>[db].[schema].[table]</c>); set by the window. Null: yes.</summary>
    public Func<IReadOnlyList<string>, bool>? ConfirmOverwrite { get; set; }

    /// <summary>Applied to every table: its source schema, or one schema of the target database for all.</summary>
    public string DefaultSchema
    {
        get => _defaultSchema;
        set
        {
            // A combo box reloading its choices pushes null for a moment: the choice stays.
            if (string.IsNullOrEmpty(value)) return;
            if (!Set(ref _defaultSchema, value)) return;
            foreach (TargetItem target in Targets) target.TargetSchema = _defaultSchema == KeepSourceSchema ? target.Schema : _defaultSchema;
        }
    }

    public string Suffix
    {
        get => _suffix;
        set
        {
            if (Set(ref _suffix, value?.Trim() ?? string.Empty)) _ = RefreshTargetsAsync();
        }
    }

    public string? SuffixProblem { get => _suffixProblem; private set => Set(ref _suffixProblem, value); }

    public string ParallelText
    {
        get => _parallelText;
        set
        {
            if (Set(ref _parallelText, value?.Trim() ?? string.Empty)) RaiseNavigation();
        }
    }

    /// <summary>Tables restored at the same time, 1 to 16.</summary>
    public int? ParallelTables => int.TryParse(ParallelText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n is >= 1 and <= 16 ? n : null;

    public bool AllOverwrite => Targets.Where(t => t.CanOverwrite).ToList() is { Count: > 0 } eligible && eligible.All(t => t.Overwrite);

    public string TargetsSummary
    {
        get
        {
            int ready = Targets.Count(t => t.IsReady);
            string into = Target.Target?.ToString() ?? "(no database chosen)";
            return ready == Targets.Count ? $"{Targets.Count} table(s) ready to restore into {into}." : $"{Targets.Count - ready} of {Targets.Count} table(s) need another name, another schema, Overwrite or a valid batch size.";
        }
    }

    // ---- Run ----

    public ObservableCollection<RunItem> Runs { get; } = new();

    public bool IsRunning { get => _isRunning; private set { if (Set(ref _isRunning, value)) RaiseNavigation(); } }

    public bool Finished { get => _finished; private set { if (Set(ref _finished, value)) RaiseNavigation(); } }

    public int RunsDone => Runs.Count(r => r.IsFinished);

    public string RunSummary { get => _runSummary ?? string.Empty; private set => Set(ref _runSummary, value); }

    public bool CanClose => !IsRunning;

    // ---- Navigation ----

    /// <summary>Back works at the end too: from the results to the names, checked again.</summary>
    public bool CanGoBack => !IsBusy && !IsRunning && (Step is DatabaseStep.Tables or DatabaseStep.Targets || (Step == DatabaseStep.RestorePoint && FromFiles) || (Step == DatabaseStep.Run && Finished));

    public bool CanGoNext => !IsBusy && !IsRunning && Step switch
    {
        DatabaseStep.BackupFiles => BackupFilePaths.Count > 0 && (_fileSets is null || SelectedBackupDatabase is not null),
        DatabaseStep.RestorePoint => Picker.SelectedPoint?.IsRestorable == true,
        DatabaseStep.Targets => Targets.Count > 0 && Targets.All(t => t.IsReady) && SuffixProblem is null && ParallelTables is not null && Target.Target is not null && !Target.IsLoading,
        DatabaseStep.Run => Finished,
        _ => false,
    };

    /// <summary>The Tables step has its own blue button; the footer button is hidden there.</summary>
    public bool ShowNext => Step is not DatabaseStep.Tables and not DatabaseStep.Setup;

    public string NextText => Step switch
    {
        DatabaseStep.Targets => $"Restore {Targets.Count} table(s)",
        DatabaseStep.Run => "Close",
        DatabaseStep.BackupFiles when _fileSets is null => "Read the files >",
        _ => "Next >",
    };

    public async Task StartAsync()
    {
        _ = LoadRemoteWarningAsync();
        if (SetupProblem is not null)
        {
            Step = DatabaseStep.Setup;
            return;
        }

        if (FromFiles)
        {
            Step = DatabaseStep.BackupFiles;
            return;
        }

        Step = DatabaseStep.RestorePoint;
        await RunBusyAsync("Reading the backup history and checking the files...", async (ct, _) => Picker.Load(await _backend.LoadRestorePointsAsync(Picker.ApplyLogs, ct)));
    }

    /// <summary>"Apply log backups" ticked or not: the points are read again, with or without the log backups.</summary>
    private async Task ReloadPointsAsync(bool withLogs)
    {
        Error = null;
        if (FromFiles)
        {
            if (_fileSets is not null && SelectedBackupDatabase is string chosen)
                Picker.Load(RestorePointPlanner.Plan(_fileSets.Sets, _fileSets.Families, _backend.FileState, chosen, null, withLogs: withLogs), "the files");
        }
        else
        {
            await RunBusyAsync(withLogs ? "Reading the log backups and checking their files..." : "Reading the backup history and checking the files...",
                async (ct, _) => Picker.Load(await _backend.LoadRestorePointsAsync(withLogs, ct)));
        }

        RaiseNavigation();
    }

    public void Shutdown()
    {
        _run?.Cancel();
        _lifetime.Cancel();
    }

    private async Task LoadRemoteWarningAsync()
    {
        try
        {
            RemoteWarning = await _backend.GetRemoteWarningAsync(_lifetime.Token);
        }
        catch (Exception)
        {
            // Only a hint.
        }
    }

    private void Back()
    {
        Error = null;
        Step = Step switch
        {
            DatabaseStep.RestorePoint when FromFiles => DatabaseStep.BackupFiles,
            DatabaseStep.Tables => DatabaseStep.RestorePoint,
            DatabaseStep.Targets => DatabaseStep.Tables,
            DatabaseStep.Run => DatabaseStep.Targets,
            _ => Step,
        };

        // From the results: the tables just restored now exist; their names are checked again (Overwrite to redo them).
        if (Step == DatabaseStep.Targets && Finished)
        {
            Finished = false;
            _ = RefreshTargetsAsync();
        }
    }

    private async Task NextAsync()
    {
        Error = null;
        switch (Step)
        {
            case DatabaseStep.BackupFiles:
                await ReadBackupFilesAsync();
                break;
            case DatabaseStep.RestorePoint:
                Step = DatabaseStep.Tables;
                await LoadTablesAsync();
                break;
            case DatabaseStep.Targets:
                List<string> replaced = Targets.Where(t => t.Overwrite).Select(t => $"[{t.TargetDatabase}].[{t.TargetSchema}].[{t.TargetName}]").ToList();
                if (replaced.Count > 0 && ConfirmOverwrite?.Invoke(replaced) == false) break;
                Step = DatabaseStep.Run;
                await RunAsync();
                break;
            case DatabaseStep.Run:
                CloseRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    private async Task LoadTablesAsync()
    {
        RestorePoint point = Point!;
        RaiseHeader();
        if (_loadedPoint == point && _tables?.Ok == true) return;

        Tables.Clear();
        DatabaseFiles.Clear();
        NeedsOptions = false;
        TablesWarning = null;
        SelectedTable = null;
        VersionProblem = null;
        Raise(nameof(VersionProblem));
        RaisePicked();
        bool completed = await RunBusyAsync("Reading the tables of the backup (its first read indexes it: up to minutes for a large compressed one)...", async (ct, progress) =>
        {
            foreach (DatabaseFileRecord file in await _backend.BackupFilesAsync(point.Base?.Set ?? point.Set, ct)) DatabaseFiles.Add(new DatabaseFileItem(file));

            TablesResult result = await _backend.ListBackupTablesAsync(point, progress, ct);
            _tables = result;
            _loadedPoint = point;
            if (!result.Ok)
            {
                Error = result.LogNotApplied ? result.Error : "The tables of the backup could not be read: " + result.Error + LogSupport.Hint(result.Error, point);
                NeedsOptions = result.NeedsNewerDriver;
                return;
            }

            TablesWarning = result.Warning;

            VersionProblem = VersionCheck.Problem(result.BackupFinishDate, point, result.LogAppliedLsn);
            Raise(nameof(VersionProblem));
            if (VersionProblem is not null) Error = VersionProblem;

            foreach (BackupTable table in result.Tables ?? Array.Empty<BackupTable>()) Tables.Add(new TableItem(table, RaisePicked, result.StatsMissing));
            SelectedTable = Tables.FirstOrDefault();
            RaisePicked();
        });

        if (!completed)
        {
            _loadedPoint = null;
            Step = DatabaseStep.RestorePoint;
            Error = "Cancelled: the backup was not read. It is indexed on its first read only; the next read opens it at once.";
        }
    }

    private void RaiseHeader()
    {
        BackupFiles.Clear();
        if (Point is not null)
        {
            foreach (BackupFileItem file in BackupFileItem.Of(Point)) BackupFiles.Add(file);
        }

        foreach (string name in new[] { nameof(BackupBadge), nameof(BackupServer), nameof(BackupVersion), nameof(BackupType), nameof(BackupSize), nameof(BackupStarted), nameof(BackupFinished), nameof(BackupCompressed), nameof(BackupCopyOnly) })
            Raise(name);
    }

    private bool Matches(TableItem table) =>
        string.IsNullOrWhiteSpace(Search) || table.FullName.IndexOf(Search.Trim(), StringComparison.OrdinalIgnoreCase) >= 0;

    private List<TableItem> VisibleTables() => TablesView.Cast<TableItem>().ToList();

    private void SetPicked(IEnumerable<TableItem> tables, bool picked)
    {
        foreach (TableItem table in tables.ToList()) table.IsPicked = picked && table.CanRestore;
        RaisePicked();
    }

    private void RaisePicked()
    {
        Raise(nameof(PickedCount));
        Raise(nameof(PickedBadge));
        Raise(nameof(PickedTotals));
        Raise(nameof(AllVisiblePicked));
        RaiseNavigation();
    }

    // ---- Targets ----

    private async Task GoToTargetsAsync()
    {
        Error = null;
        Targets.Clear();
        foreach (TableItem table in Tables.Where(t => t.IsPicked))
        {
            var target = new TargetItem(table, RaiseTargets, UpdateState) { Filegroup = DefaultFilegroup, Compression = DefaultCompression, BatchSizeText = DefaultBatchSize };
            if (DefaultSchema != KeepSourceSchema) target.TargetSchema = DefaultSchema;
            Targets.Add(target);
        }

        Step = DatabaseStep.Targets;
        if (Target.Target is null) await Target.InitializeAsync();
        else await RefreshTargetsAsync();
    }

    private async Task RefreshTargetsAsync()
    {
        if (Step != DatabaseStep.Targets || Point is null || Target.Target is not RestoreTarget target) return;
        // Empty is allowed: each row then checks it is not its own source table (another database or schema).
        SuffixProblem = RestoreNaming.CheckSuffix(Suffix, allowEmpty: true);
        if (SuffixProblem is not null)
        {
            RaiseTargets();
            return;
        }

        try
        {
            _existing = await _backend.ExistingObjectsAsync(target, _lifetime.Token);
        }
        catch (Exception ex)
        {
            Error = "The names cannot be checked: " + ex.Message;
            return;
        }

        foreach (TargetItem row in Targets) UpdateState(row);
        RaiseTargets();
    }

    /// <summary>The target name and state of one row, from the last list of the target's objects.</summary>
    private void UpdateState(TargetItem row)
    {
        if (Point is null || Target.Target is not RestoreTarget target) return;
        row.TargetDatabase = target.Database;
        string? name = RestoreNaming.TargetName(row.Name, Suffix, Point.FinishDate, out string? problem, allowEmptySuffix: true);
        row.TargetName = name ?? string.Empty;
        row.State = name is null ? TargetState.ExistsOther
            : RestoreNaming.IsSourceTable(Target.IsSource, row.Schema, row.Name, row.TargetSchema, name) ? TargetState.SameAsSource
            : !Target.HasSchema(row.TargetSchema) ? TargetState.SchemaMissing
            : RestoreTargets.StateOf(row.TargetSchema, name, _existing);
        if (problem is not null) SuffixProblem = problem;
        RaiseTargets();
    }

    private void ToggleOverwriteAll()
    {
        bool value = !AllOverwrite;
        foreach (TargetItem target in Targets.Where(t => t.CanOverwrite)) target.Overwrite = value;
        RaiseTargets();
    }

    private void RaiseTargets()
    {
        Raise(nameof(AllOverwrite));
        Raise(nameof(TargetsSummary));
        RaiseNavigation();
    }

    // ---- Run ----

    private async Task RunAsync()
    {
        RestorePoint point = Point!;
        RestoreTarget destination = Target.Target!;
        int parallel = ParallelTables ?? DefaultParallelTables;
        Runs.Clear();
        foreach (TargetItem target in Targets) Runs.Add(new RunItem(target, _dispatcher));
        Raise(nameof(RunsDone));

        _run = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        CancellationToken ct = _run.Token;
        _summaryText = null;
        DateTime started = DateTime.Now;
        _runClock.Restart();
        IsRunning = true;
        UpdateRunSummary();

        // The time of the run in the header, every second.
        _runTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => UpdateRunSummary(), _dispatcher);
        _runTimer.Start();
        using var gate = new SemaphoreSlim(parallel);
        try
        {
            await Task.WhenAll(Runs.Select(async run =>
            {
                try
                {
                    await gate.WaitAsync(ct);
                }
                catch (OperationCanceledException)
                {
                    Finish(run, RunState.Cancelled);
                    return;
                }

                try
                {
                    await RestoreOneAsync(run, point, destination, parallel, ct);
                }
                finally
                {
                    gate.Release();
                }
            }));
        }
        finally
        {
            _runClock.Stop();
            _runTimer.Stop();
            _runTimer = null;
            List<TableRestoreResult> results = Results();
            _summaryText = RestoreSummary.Markdown(
                $"FastRestore: {results.Count} table(s) of {_node.Database}, {point.Kind.ToString().ToLowerInvariant()} backup of {point.FinishDate:yyyy-MM-dd HH:mm:ss}",
                new[]
                {
                    $"Source: {_backend.Source.Server} / {_node.Database}; backup files: {string.Join(", ", point.Files)}",
                    $"Into: {destination}, {parallel} table(s) at a time",
                    $"Run: {started:yyyy-MM-dd HH:mm:ss} to {DateTime.Now:HH:mm:ss}; FastTransfer logs: {_backend.LogDirectory}",
                },
                results,
                _runClock.Elapsed);
            _backend.Report(_summaryText);
            IsRunning = false;
            Finished = true;
            UpdateRunSummary();
        }
    }

    /// <summary>The result of each table, in the order of the list; a table without one (cannot happen) counts as cancelled.</summary>
    private List<TableRestoreResult> Results() =>
        Runs.Select(r => r.Result ?? new TableRestoreResult { Source = $"{r.Target.Schema}.{r.Target.Name}", State = TableRestoreState.Cancelled }).ToList();

    private async Task RestoreOneAsync(RunItem run, RestorePoint point, RestoreTarget destination, int parallel, CancellationToken ct)
    {
        TargetItem target = run.Target;
        BackupTable table = target.Table.Table;
        bool created = false;
        run.Start();
        run.State = RunState.Running;
        run.Status = "Creating the table";
        string runId = FastTransferCommand.NewRunId();
        run.LogFile = Path.Combine(_backend.LogDirectory, FastTransferCommand.LogFileName(destination.Database, table.Schema, table.Name, runId));
        try
        {
            if (target.Overwrite)
            {
                run.Append($"Dropping [{target.TargetSchema}].[{target.TargetName}], restored earlier by FastRestore.");
                await _backend.ExecuteSqlAsync(destination, TableDdl.DropCreated(target.TargetSchema, target.TargetName), ct);
            }

            string description =
                $"Restored by SSMS FastRestore on {DateTime.Now:yyyy-MM-dd HH:mm:ss} by {Environment.UserDomainName}\\{Environment.UserName}" +
                $" from {_node.Database}.{table.Schema}.{table.Name}, {point.Kind.ToString().ToLowerInvariant()} backup of {point.FinishDate:yyyy-MM-dd HH:mm:ss}: " +
                string.Join("; ", point.Files);
            IReadOnlyList<BackupColumn> columns = RestoreTargets.ColumnsOf(table);
            TableCompression compression = target.CompressionValue;
            string storage = compression == TableCompression.Columnstore ? ", clustered columnstore" : string.Empty;
            try
            {
                await _backend.ExecuteSqlAsync(destination, TableDdl.CreateHeap(target.TargetSchema, target.TargetName, columns, description, target.Filegroup, compression), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && compression == TableCompression.Columnstore)
            {
                // The columnstore index is created with the table, before the load: if SQL Server refuses it, PAGE instead.
                run.Append($"The clustered columnstore index could not be created ({ex.Message}). Creating the table with PAGE compression.");
                compression = TableCompression.Page;
                storage = " (PAGE: the columnstore index was refused)";
                await CreateWithoutComputedIfNeededAsync();
            }
            catch (Exception ex) when (ex is not OperationCanceledException && columns.Any(c => c.IsComputed))
            {
                run.Append($"The computed column(s) could not be created ({ex.Message}). Creating the table without them.");
                columns = ComputedColumns.StoredOnly(columns);
                await _backend.ExecuteSqlAsync(destination, TableDdl.CreateHeap(target.TargetSchema, target.TargetName, columns, description, target.Filegroup, compression), ct);
            }

            async Task CreateWithoutComputedIfNeededAsync()
            {
                try
                {
                    await _backend.ExecuteSqlAsync(destination, TableDdl.CreateHeap(target.TargetSchema, target.TargetName, columns, description, target.Filegroup, compression), ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException && columns.Any(c => c.IsComputed))
                {
                    run.Append($"The computed column(s) could not be created ({ex.Message}). Creating the table without them.");
                    columns = ComputedColumns.StoredOnly(columns);
                    await _backend.ExecuteSqlAsync(destination, TableDdl.CreateHeap(target.TargetSchema, target.TargetName, columns, description, target.Filegroup, compression), ct);
                }
            }

            created = true;
            run.Status = $"Loading {table.Rows:N0} rows";
            var request = new FastTransferRequest
            {
                RunId = runId,
                Point = point,
                SourceSchema = table.Schema,
                SourceTable = table.Name,
                TargetServer = destination.FastTransferServer,
                TargetDatabase = destination.Database,
                TargetSchema = target.TargetSchema,
                TargetTable = target.TargetName,
                LicensePath = _backend.FastTransfer!.LicensePath!,
                ExpectedRows = table.Rows,
                // The degree of the row: 1 (method None) below 500 MB of data by default, -4 up to 10 GB, -3 above.
                Degree = target.Degree,
                BulkBatchSize = target.BatchSize,
                KeepLogOut = _tables?.LogKeptOut == true,
            };
            int exitCode = await _backend.RunFastTransferAsync(FastTransferCommand.Arguments(request), run.LogFile, run.Append, ct);
            if (exitCode != 0) throw new InvalidOperationException($"FastTransfer failed (exit code {exitCode}).");

            created = false;
            Finish(run, RunState.Done, note: storage);
        }
        catch (OperationCanceledException)
        {
            Finish(run, RunState.Cancelled);
        }
        catch (Exception ex)
        {
            run.Append(ex.Message);
            Finish(run, RunState.Failed, ex.Message);
        }
        finally
        {
            if (created)
            {
                try
                {
                    await _backend.ExecuteSqlAsync(destination, TableDdl.DropCreated(target.TargetSchema, target.TargetName), CancellationToken.None);
                    run.Append($"[{target.TargetSchema}].[{target.TargetName}], created by this restore, was dropped.");
                }
                catch (Exception ex)
                {
                    run.Append($"Could not drop [{target.TargetSchema}].[{target.TargetName}]: {ex.Message}");
                }
            }
        }
    }

    /// <summary>Ends a table: its result at once (the clock stopped), its state and status on the UI thread.</summary>
    private void Finish(RunItem run, RunState state, string? error = null, string? note = null)
    {
        TableRestoreResult result = run.End(state, error);
        string status = state switch
        {
            RunState.Done => RestoreSummary.Restored(result, note),
            RunState.Failed => "✖ " + error,
            _ => "Cancelled",
        };
        _dispatcher.BeginInvoke((Action)(() =>
        {
            run.State = state;
            run.Status = status;
            if (state != RunState.Done) run.IsLogOpen = true;
            Raise(nameof(RunsDone));
            UpdateRunSummary();
        }));
    }

    /// <summary>While it runs: how many tables are done and the time; at the end: the totals and the throughputs.</summary>
    private void UpdateRunSummary()
    {
        if (!IsRunning && _summaryText is not null)
        {
            RunSummary = RestoreSummary.Totals(Results(), _runClock.Elapsed);
        }
        else
        {
            int done = Runs.Count(r => r.State == RunState.Done);
            int failed = Runs.Count(r => r.IsFailed);
            int running = Runs.Count(r => r.IsRunning);
            RunSummary = $"{done} of {Runs.Count} restored" + (failed > 0 ? $", {failed} failed or cancelled" : string.Empty) + (running > 0 ? $", {running} running" : string.Empty) +
                         " · " + RestoreSummary.Duration(_runClock.Elapsed);
        }

        Raise(nameof(RunsDone));
    }

    // ---- Helpers ----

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
    private void RaiseNavigation()
    {
        Raise(nameof(CanGoBack));
        Raise(nameof(CanGoNext));
        Raise(nameof(NextText));
        Raise(nameof(ShowNext));
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    private static string FormatRows(long rows) =>
        rows >= 1_000_000 ? (rows / 1_000_000d).ToString("0.#", CultureInfo.CurrentCulture) + "M" :
        rows >= 10_000 ? (rows / 1_000d).ToString("0.#", CultureInfo.CurrentCulture) + "K" :
        rows.ToString("N0", CultureInfo.CurrentCulture);

    private static string Duration(TimeSpan span) =>
        span.TotalHours >= 1 ? $"{(int)span.TotalHours} h {span.Minutes} min" : span.TotalMinutes >= 1 ? $"{(int)span.TotalMinutes} min" : $"{span.Seconds} s";

    private static void Copy(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        try
        {
            System.Windows.Clipboard.SetText(text);
        }
        catch (Exception)
        {
            // The clipboard can be held by another program: the text stays selectable.
        }
    }

    private static void Open(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception)
        {
            // The link is also shown as text.
        }
    }
}
