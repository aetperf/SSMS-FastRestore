using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FastRestore.Core;
using FastRestore.Core.Backups;
using FastRestore.UI;
using FastRestore.Vsix;

namespace FastRestore.UI.Smoke;

/// <summary>
/// "Apply log backups" for real (FastTransfer 1.1.5+, ArpeMSBackup 0.8.1+): <c>FASTRESTORE_LIVE_LOGS=&lt;target database&gt;</c>
/// and a source database with log backups in msdb. The latest restorable log point is chosen in both assistants, and
/// its tables are restored into the target database with the suffix <c>_log_live</c>.
/// </summary>
internal static partial class Program
{
    private const string LogSuffix = "_log_live";

    private static async Task LogsLive(string targetDatabase)
    {
        var node = ObjectExplorerNode.FromNavigationContext($"Server[@Name='{_server}']/Database[@Name='{_database}']");
        RestoreBackend backend = Backend(node);
        var model = new DatabaseRestoreViewModel(backend, node);
        var window = new DatabaseRestoreWindow(model);
        model.ConfirmOverwrite = tables => { _log.Write("Confirmed the overwrite of " + string.Join(", ", tables)); return true; };
        Show(window);
        RestorePointPickerViewModel picker = model.Picker;

        await Until(() => !model.IsBusy && picker.SelectedPoint is not null, "a restore point is selected", 60);
        Check(!picker.ApplyLogs && picker.SelectedPoint!.Point.Kind != RestorePointKind.Log, "by default the log backups are not applied: a full or differential point");
        Check(picker.CanApplyLogs, "this FastTransfer applies log backups: " + picker.ApplyLogsNote);

        picker.ApplyLogs = true;
        await Until(() => !model.IsBusy && picker.Days.Values.Any(d => d.Points.Any(p => p.Kind == RestorePointKind.Log)), "the log backups are read", 120);
        RestorePoint? latest = picker.Days.Values.SelectMany(d => d.Points).Where(p => p.Kind == RestorePointKind.Log && p.IsRestorable).OrderByDescending(p => p.FinishDate).ThenByDescending(p => p.Set.SetId).FirstOrDefault();
        Check(latest is not null, "a log backup of the database can be restored");
        if (latest is null)
        {
            window.Close();
            return;
        }

        picker.SelectedDate = latest.FinishDate.Date;
        picker.SelectedPoint = picker.DayPoints.First(i => i.Point == latest);
        _log.Write($"Log point {latest.FinishDate:yyyy-MM-dd HH:mm:ss}: {latest.Describe()}; {string.Join(", ", latest.Files)}");
        await Snapshot(window, "logs-live-1-point");

        model.NextCommand.Execute(null);
        await Until(() => !model.IsBusy && (model.Tables.Count > 0 || model.Error is not null), "the tables are listed with the log applied", 900);
        Check(model.Error is null, "the tables are listed with the log applied: " + model.Error);
        Check(model.VersionProblem is null, "the log was applied up to the log backup chosen: " + model.VersionProblem);

        // Small tables: this checks the path, not the throughput.
        foreach (TableItem table in model.Tables.Where(t => t.Table.Error is null).OrderBy(t => t.Table.Rows).Take(3)) table.IsPicked = true;
        string[] picked = model.Tables.Where(t => t.IsPicked).Select(t => t.FullName).ToArray();
        Check(picked.Length > 0, "tables picked: " + string.Join(", ", picked));
        await Snapshot(window, "logs-live-2-tables");

        model.RestoreCommand.Execute(null);
        await Until(() => model.Step == DatabaseStep.Targets && !model.IsBusy && !model.Target.IsLoading && model.Targets.All(t => t.TargetName.Length > 0), "the target names are checked", 60);
        model.Target.Database = targetDatabase;
        model.Suffix = LogSuffix;
        await Until(() => !model.IsBusy && model.Target.Target?.Database == targetDatabase && model.Targets.All(t => t.TargetName.EndsWith(LogSuffix)), "the names follow the suffix in the target database", 60);
        await Task.Delay(800);
        if (model.Targets.Any(t => t.CanOverwrite && !t.Overwrite)) model.ToggleOverwriteAllCommand.Execute(null);
        await Task.Delay(300);
        Check(model.CanGoNext, "ready to restore: " + model.TargetsSummary);
        await Snapshot(window, "logs-live-3-targets");

        model.NextCommand.Execute(null);
        await Until(() => model.Finished, "the restore ends", 900);
        foreach (RunItem run in model.Runs)
        {
            Restored.Add($"{run.Target.Schema}|{run.Target.Name}|{run.Target.TargetDatabase}|{run.Target.TargetSchema}|{run.Target.TargetName}|{run.State}|{run.Status}");
            Check(run.State == RunState.Done, $"{run.Title}: {run.State} {run.Status}");
            Check(run.Log.Contains("adbc.arpemsbackup.restore_log=true"), $"{run.Title}: FastTransfer was asked to apply the log backups");
        }

        if (model.Runs.Count > 0) File.WriteAllText(Path.Combine(_output, "log-logs-live.txt"), model.Runs[0].Log);
        await Snapshot(window, "logs-live-4-done");
        window.Close();

        if (picked.Length > 0) await LogsLiveTable(picked[0], latest, targetDatabase);
    }

    /// <summary>The table assistant at the same log point: the version read and the LSN the log is applied to are checked before the table is created.</summary>
    private static async Task LogsLiveTable(string fullName, RestorePoint latest, string targetDatabase)
    {
        string[] parts = fullName.Split(new[] { '.' }, 2);
        var node = ObjectExplorerNode.FromNavigationContext($"Server[@Name='{_server}']/Database[@Name='{_database}']/Table[@Name='{parts[1]}' and @Schema='{parts[0]}']");
        var model = new RestoreWizardViewModel(Backend(node), node);
        var window = new RestoreWizardWindow(model);
        model.ConfirmOverwrite = tables => { _log.Write("Confirmed the overwrite of " + string.Join(", ", tables)); return true; };
        Show(window);
        RestorePointPickerViewModel picker = model.Picker;

        await Until(() => !model.IsBusy && model.SelectedPoint is not null, "a restore point is selected (table)", 60);
        picker.ApplyLogs = true;
        await Until(() => !model.IsBusy && picker.Days.Values.Any(d => d.Points.Any(p => p.Kind == RestorePointKind.Log)), "the log backups are read (table)", 120);
        picker.SelectedDate = latest.FinishDate.Date;
        picker.SelectedPoint = picker.DayPoints.FirstOrDefault(i => i.Point.Set.BackupSetUuid == latest.Set.BackupSetUuid);
        Check(model.SelectedPoint?.Point.Kind == RestorePointKind.Log, "the same log point is chosen (table)");
        await Snapshot(window, "logs-live-5-table-point");

        model.NextCommand.Execute(null);
        await Until(() => model.Step == WizardStep.Target && !model.IsBusy && !model.Target.IsLoading, "the target step", 600);
        model.Target.Database = targetDatabase;
        model.Suffix = LogSuffix;
        await Until(() => model.Target.Target?.Database == targetDatabase && (model.CanOverwrite || model.NameIsFree), "the name is checked", 60);
        if (model.CanOverwrite) model.Overwrite = true;
        await Task.Delay(300);

        model.NextCommand.Execute(null);
        await Until(() => model.Step == WizardStep.Summary && (model.Ddl is not null || model.Error is not null), "the summary is ready", 600);
        Check(model.Error is null, "the table is read with the log applied: " + model.Error);
        Check(model.Command is not null && model.Command.Contains("adbc.arpemsbackup.restore_log=true"), "the command shown applies the log backups: " + model.Command);
        await Snapshot(window, "logs-live-6-table-summary");

        model.NextCommand.Execute(null);
        await Until(() => model.Finished, "the table restore ends", 600);
        Check(model.Error is null, "the table restore succeeded: " + model.Error);
        Check(model.Log.Contains("log backup(s) applied up to LSN"), "the log says up to which LSN the log backups were applied");
        File.WriteAllText(Path.Combine(_output, "log-logs-live-table.txt"), model.Log);
        await Snapshot(window, "logs-live-7-table-done");
        window.Close();
    }
}
