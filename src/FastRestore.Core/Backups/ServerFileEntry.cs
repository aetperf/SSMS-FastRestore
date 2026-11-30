namespace FastRestore.Core.Backups;

/// <summary>A folder or a file of a directory of the SQL Server's disks (the SqlServer backup file browser).</summary>
public sealed class ServerFileEntry
{
    public ServerFileEntry(string name, bool isDirectory, long? size = null)
    {
        Name = name;
        IsDirectory = isDirectory;
        Size = size;
    }

    public string Name { get; }

    public bool IsDirectory { get; }

    public long? Size { get; }

    /// <summary>
    /// The directory listing of a path: <c>sys.dm_os_enumerate_filesystem</c> (SQL Server 2017+, VIEW SERVER STATE);
    /// <c>xp_dirtree</c> (subdirectory, depth, file) when that view is refused.
    /// </summary>
    public const string ListQuery =
        "SELECT file_or_directory_name, CAST(is_directory AS bit), size_in_bytes FROM sys.dm_os_enumerate_filesystem(@path, N'*') " +
        "WHERE level = 0 ORDER BY is_directory DESC, file_or_directory_name;";

    public const string ListQueryFallback = "EXEC master.sys.xp_dirtree @path, 1, 1;";

    /// <summary>The drives: <c>sys.dm_os_enumerate_fixed_drives</c> (2017+), else <c>xp_fixeddrives</c> (letter, MB free).</summary>
    public const string DrivesQuery = "SELECT fixed_drive_path FROM sys.dm_os_enumerate_fixed_drives ORDER BY fixed_drive_path;";

    public const string DrivesQueryFallback = "EXEC master.sys.xp_fixeddrives;";
}
