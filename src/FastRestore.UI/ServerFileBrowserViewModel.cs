using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FastRestore.Core.Backups;

namespace FastRestore.UI;

/// <summary>A folder or a file in the SQL Server browser.</summary>
public sealed class ServerFileItem
{
    public ServerFileItem(string fullPath, string name, bool isDirectory, long? size)
    {
        FullPath = fullPath;
        Name = name;
        IsDirectory = isDirectory;
        Size = size;
    }

    public string FullPath { get; }
    public string Name { get; }
    public bool IsDirectory { get; }
    public long? Size { get; }
    public string Icon => IsDirectory ? "📁" : "🗎";
    public string SizeText => Size is long s && !IsDirectory ? FastRestore.Core.Restore.Sizes.Bytes(s) : string.Empty;
}

/// <summary>
/// The disks of the SQL Server, as SSMS's Locate Backup File shows them: its drives, then folders and backup files, read
/// through the connection (<c>sys.dm_os_enumerate_filesystem</c>, else <c>xp_dirtree</c>).
/// </summary>
public sealed class ServerFileBrowserViewModel : ObservableObject
{
    /// <summary>The extensions of SSMS's "Backup Files" filter.</summary>
    public static readonly string[] BackupExtensions = { ".bak", ".dif", ".diff", ".trn", ".log", ".tlog" };

    private readonly IRestoreBackend _backend;
    private readonly CancellationToken _lifetime;
    private string _path = string.Empty;
    private string? _error;
    private bool _isLoading;
    private bool _allFiles;
    private List<ServerFileItem> _entries = new();

    public ServerFileBrowserViewModel(IRestoreBackend backend, CancellationToken lifetime)
    {
        _backend = backend;
        _lifetime = lifetime;
        UpCommand = new RelayCommand(() => _ = OpenAsync(Parent(Path)), () => !IsLoading && Path.Length > 0);
        GoCommand = new RelayCommand(() => _ = OpenAsync(Path), () => !IsLoading);
    }

    public RelayCommand UpCommand { get; }
    public RelayCommand GoCommand { get; }

    /// <summary>The folder shown; empty: the drives.</summary>
    public string Path { get => _path; set => Set(ref _path, value); }

    public ObservableCollection<ServerFileItem> Items { get; } = new();

    public string? Error { get => _error; private set => Set(ref _error, value); }

    public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }

    /// <summary>All files, not only the backup ones.</summary>
    public bool AllFiles
    {
        get => _allFiles;
        set
        {
            if (Set(ref _allFiles, value)) Show();
        }
    }

    public string Server => _backend.Source.Server;

    public Task StartAsync() => OpenAsync(string.Empty);

    /// <summary>A folder opens; a file is what the user picks (the window's OK).</summary>
    public async Task OpenAsync(string path)
    {
        Error = null;
        IsLoading = true;
        try
        {
            if (path.Length == 0)
            {
                IReadOnlyList<string> drives = await _backend.ServerDrivesAsync(_lifetime);
                _entries = drives.Select(d => new ServerFileItem(d, d, true, null)).ToList();
            }
            else
            {
                string folder = path.EndsWith("\\", StringComparison.Ordinal) ? path : path + "\\";
                IReadOnlyList<ServerFileEntry> entries = await _backend.ServerDirectoryAsync(folder, _lifetime);
                _entries = entries.Select(e => new ServerFileItem(folder + e.Name, e.Name, e.IsDirectory, e.Size)).ToList();
                path = folder;
            }

            Path = path;
            Show();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Error = $"{(path.Length == 0 ? "The drives of the server" : path)} cannot be listed: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }

    private void Show()
    {
        Items.Clear();
        foreach (ServerFileItem item in _entries.Where(e => e.IsDirectory || AllFiles || IsBackupFile(e.Name))) Items.Add(item);
    }

    public static bool IsBackupFile(string name) =>
        BackupExtensions.Contains(System.IO.Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    /// <summary>The folder above; the drives above a root.</summary>
    public static string Parent(string path)
    {
        string trimmed = path.TrimEnd('\\');
        int slash = trimmed.LastIndexOf('\\');
        return slash < 0 ? string.Empty : trimmed.Substring(0, slash + 1);
    }
}
