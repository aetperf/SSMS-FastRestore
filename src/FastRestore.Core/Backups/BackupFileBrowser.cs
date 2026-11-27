namespace FastRestore.Core.Backups;

/// <summary>Where the user picks backup files (FastRestore Tables from BackupSet...).</summary>
public enum BackupFileBrowser
{
    /// <summary>The Windows file dialog, on the machine running SSMS: where FastTransfer reads the files.</summary>
    WindowsExplorer,

    /// <summary>The disks of the SQL Server, as SSMS's "Locate Backup File" shows them (the paths must also be valid here).</summary>
    SqlServer,
}

public static class BackupFileBrowsers
{
    /// <summary>A setting as Tools › Options stores it (the name of the value); the Windows dialog when unknown.</summary>
    public static BackupFileBrowser Parse(string? value) =>
        string.Equals(value?.Trim(), nameof(BackupFileBrowser.SqlServer), System.StringComparison.OrdinalIgnoreCase) ? BackupFileBrowser.SqlServer : BackupFileBrowser.WindowsExplorer;
}
