using System;
using System.IO;
using System.Reflection;

namespace FastRestore.Vsix;

/// <summary>The Output window pane of SSMS, here a file.</summary>
internal sealed class OutputLog
{
    private readonly string _file;

    public OutputLog(string file) => _file = file;

    public void Write(string message)
    {
        lock (this) File.AppendAllText(_file, $"{DateTime.Now:HH:mm:ss} {message}{Environment.NewLine}");
    }
}

/// <summary>SSMS loads Microsoft.Data.SqlClient; here, the package referenced.</summary>
internal static class SsmsApi
{
    internal static Assembly? FindAssembly(string name) =>
        name == typeof(Microsoft.Data.SqlClient.SqlConnection).Assembly.GetName().Name ? typeof(Microsoft.Data.SqlClient.SqlConnection).Assembly : null;
}

/// <summary>Tools › Options › FastRestore: the same settings, without the DialogPage (which needs Visual Studio).</summary>
internal sealed class OptionsPage
{
    public string FastTransferPath { get; set; } = string.Empty;

    public string LicensePath { get; set; } = string.Empty;

    public bool AllowUnsignedFastTransfer { get; set; }

    public FastRestore.Core.Backups.BackupIndexing IndexRead { get; set; } = FastRestore.Core.Backups.BackupIndexing.FastIndex;

    public FastRestore.Core.Backups.BackupFileBrowser FileBrowser { get; set; } = FastRestore.Core.Backups.BackupFileBrowser.WindowsExplorer;

    public string? ResolveFastTransferPath() => string.IsNullOrWhiteSpace(FastTransferPath) ? null : FastTransferPath.Trim().Trim('"');
}
