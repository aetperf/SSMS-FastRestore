using System.Collections.Generic;

namespace FastRestore.Core.Backups;

/// <summary>
/// How the ArpeMSBackup driver indexes a compressed full backup on its first open (driver 0.6.0 or later).
/// </summary>
public enum BackupIndexing
{
    /// <summary>
    /// The default: an XPRESS block is decompressed only as far as the page headers that name its extents (12 times less
    /// processor on a large backup, which leaves it to the SQL Server of the machine).
    /// </summary>
    FastIndex,

    /// <summary>Every page header is read, every block decompressed whole.</summary>
    FullRead,
}

/// <summary>
/// The setting reaches the driver through its environment variable, in FastRestore.Engine and in FastTransfer alike (the
/// one index file of the backup, built by the engine, then read back by FastTransfer); a driver older than 0.6.0 ignores
/// it and reads every page header anyway.
/// </summary>
public static class BackupIndexingEnvironment
{
    public const string Variable = "ARPEMSBACKUP_INDEX_READ";

    /// <summary>The variable of a process FastRestore starts: set for FullRead, removed for FastIndex (a value of the
    /// machine must not decide against the option).</summary>
    public static KeyValuePair<string, string?> For(BackupIndexing indexing) =>
        new(Variable, indexing == BackupIndexing.FullRead ? "full" : null);

    /// <summary>A setting as Tools › Options stores it (the name of the value); FastIndex when unknown.</summary>
    public static BackupIndexing Parse(string? value) =>
        string.Equals(value?.Trim(), nameof(BackupIndexing.FullRead), System.StringComparison.OrdinalIgnoreCase) ? BackupIndexing.FullRead : BackupIndexing.FastIndex;
}
