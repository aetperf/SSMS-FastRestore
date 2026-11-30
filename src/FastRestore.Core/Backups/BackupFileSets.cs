using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FastRestore.Core.Engine;

namespace FastRestore.Core.Backups;

/// <summary>
/// The backup sets of files the user picked (<see cref="SetsResult"/>, read by the backup driver), in the shape of msdb's
/// history (<see cref="BackupSetRecord"/>, <see cref="MediaFamilyRecord"/>): the same <see cref="RestorePointPlanner"/> then
/// tells the restore points, each with its files.
/// </summary>
public sealed class BackupFileSets
{
    private BackupFileSets(List<BackupSetRecord> sets, List<MediaFamilyRecord> families, List<string> problems)
    {
        Sets = sets;
        Families = families;
        Problems = problems;
    }

    public IReadOnlyList<BackupSetRecord> Sets { get; }

    public IReadOnlyList<MediaFamilyRecord> Families { get; }

    /// <summary>Files that cannot be read (no backup, a backup striped over files not all given).</summary>
    public IReadOnlyList<string> Problems { get; }

    /// <summary>The databases with a full or a differential backup in the files, by name.</summary>
    public IReadOnlyList<string> Databases =>
        Sets.Where(s => s.IsFull || s.IsDifferential).Select(s => s.DatabaseName).Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// What to tell of the log backups among the files (the driver lists them from 0.8.0): they are left out, a table is
    /// restored as a full or differential backup holds it. Null when there is none.
    /// </summary>
    public string? LogBackupsNote
    {
        get
        {
            int logs = Sets.Count(s => s.IsLog);
            return logs == 0 ? null
                : (logs == 1 ? "1 log backup in these files is not used" : $"{logs} log backups in these files are not used") +
                  " unless Apply log backups is ticked on the next screen: a table is restored as of the end of a full or differential backup.";
        }
    }

    /// <param name="state">What this machine sees of a file: the size of a backup is that of its files, summed (the driver
    /// does not tell it); more than the backup when its files hold other backups too.</param>
    /// <param name="compressed">Whether a file is a compressed backup (<see cref="IsCompressedFile"/>), null if unknown.</param>
    public static BackupFileSets From(IEnumerable<BackupSetRow> rows, Func<string, BackupFileState>? state = null, Func<string, bool?>? compressed = null)
    {
        var sets = new List<BackupSetRecord>();
        var families = new List<MediaFamilyRecord>();
        var problems = new List<string>();
        var mediaDone = new HashSet<int>();
        List<BackupSetRow> all = rows.ToList();
        int id = 0;
        foreach (BackupSetRow row in all.OrderBy(r => r.MediaSet).ThenBy(r => r.Position ?? 0))
        {
            if (!string.IsNullOrEmpty(row.Problem))
            {
                problems.Add(row.Problem!);
                continue;
            }

            if (row.MediaSet > 0 && mediaDone.Add(row.MediaSet))
            {
                string[] files = (row.Files ?? string.Empty).Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
                for (int k = 0; k < files.Length; k++)
                    families.Add(new MediaFamilyRecord { MediaSetId = row.MediaSet, FamilySequenceNumber = k + 1, DeviceType = 2, PhysicalDeviceName = files[k] });
            }

            if (row.Position is not int position || row.Kind is null)
            {
                // a file read without a backup set in it (not a backup, or one whose sets are all gone)
                problems.Add($"{row.Files}: no backup set in this file.");
                continue;
            }

            string[] media = (row.Files ?? string.Empty).Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            long?[] lengths = state is null ? Array.Empty<long?>() : media.Select(f => state(f) is { Exists: true } s ? s.Length : null).ToArray();
            sets.Add(new BackupSetRecord
            {
                DatabaseName = row.DatabaseName ?? string.Empty,
                SetId = ++id,
                BackupSetUuid = Guid.TryParse(row.BackupSetGuid, out Guid uuid) ? uuid : Guid.Empty,
                DatabaseGuid = Guid.TryParse(row.FamilyGuid, out Guid family) ? family : Guid.Empty,
                Type = TypeOf(row.Kind),
                IsCopyOnly = row.Kind.StartsWith("copy-only", StringComparison.OrdinalIgnoreCase),
                DifferentialBaseGuid = Guid.TryParse(row.DifferentialBaseGuid, out Guid baseGuid) ? baseGuid : null,
                FinishDate = Date(row.FinishDate) ?? DateTime.MinValue,
                StartDate = Date(row.StartDate),
                Position = position,
                MediaSetId = row.MediaSet,
                IsDamaged = !row.Complete,
                ServerName = row.ServerName,
                SoftwareVersion = row.SoftwareVersion,
                CompressedSize = lengths.Length > 0 && lengths.All(l => l is not null) ? lengths.Sum() : null,
                Compressed = media.Length > 0 ? compressed?.Invoke(media[0]) : null,
                FirstLsn = Lsn(row.FirstLsn),
                LastLsn = Lsn(row.LastLsn),
            });
        }

        return new BackupFileSets(sets, families, problems);
    }

    /// <summary>
    /// A compressed backup file starts with <c>MSSQLBAK</c>, an uncompressed one with the tape header <c>TAPE</c>; null when
    /// the file cannot be read or is neither.
    /// </summary>
    public static bool? IsCompressedFile(string path)
    {
        try
        {
            using var stream = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite);
            var head = new byte[8];
            int read = stream.Read(head, 0, head.Length);
            string text = System.Text.Encoding.ASCII.GetString(head, 0, read);
            return text == "MSSQLBAK" ? true : text.StartsWith("TAPE", StringComparison.Ordinal) ? false : null;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>msdb's <c>type</c>: <c>D</c> full, <c>I</c> differential, <c>L</c> log, <c>F</c> file, filegroup or partial.</summary>
    public static char TypeOf(string kind) => kind.ToLowerInvariant() switch
    {
        "full" or "copy-only full" => 'D',
        "differential" or "copy-only differential" or "multi-base differential" => 'I',
        "log" => 'L',
        _ when kind.StartsWith("file", StringComparison.OrdinalIgnoreCase) => 'F',
        _ => '?',
    };

    /// <summary>
    /// The driver's <c>vlf:block:slot</c> (decimal) as msdb's number: the VLF, the block on 10 digits, the slot on 5
    /// (<c>44:3617:1</c> is <c>44000000361700001</c>). Null when absent, or <c>0:0:0</c>.
    /// </summary>
    public static decimal? Lsn(string? text)
    {
        string[] parts = (text ?? string.Empty).Split(':');
        if (parts.Length != 3) return null;
        if (!ulong.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out ulong vlf) ||
            !ulong.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out ulong block) ||
            !ulong.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out ulong slot)) return null;
        if (block > 9_999_999_999 || slot > 99_999) return null;
        decimal lsn = vlf * 1_000_000_000_000_000m + block * 100_000m + slot;
        return lsn == 0 ? null : lsn;
    }

    /// <summary>
    /// An LSN as the driver writes it in the metadata of a read, <c>vlf:block:slot</c> in hexadecimal
    /// (<c>0000002E:00000192:0001</c>), as msdb's number (<c>46000000040200001</c>). Null when it is not one.
    /// </summary>
    public static decimal? HexLsn(string? text)
    {
        string[] parts = (text ?? string.Empty).Trim().Split(':');
        if (parts.Length != 3) return null;
        if (!ulong.TryParse(parts[0], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong vlf) ||
            !ulong.TryParse(parts[1], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong block) ||
            !ulong.TryParse(parts[2], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong slot)) return null;
        return Lsn($"{vlf}:{block}:{slot}");
    }

    private static DateTime? Date(string? text) =>
        DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d) ? d : null;
}
