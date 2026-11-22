using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FastRestore.Core.Restore;

namespace FastRestore.UI;

/// <summary>
/// The instance and database the tables are restored into: the source's by default; another database of the same
/// instance, or another instance (Windows authentication), on request. Lists the schemas of the database chosen.
/// </summary>
public sealed class TargetSelectorViewModel : ObservableObject
{
    private readonly IRestoreBackend _backend;
    private readonly CancellationToken _lifetime;
    private string _serverText;
    private string _server;
    private string? _database;
    private bool _isLoading;
    private string? _status;
    private bool _suspendDatabaseChange;

    public TargetSelectorViewModel(IRestoreBackend backend, CancellationToken lifetime)
    {
        _backend = backend;
        _lifetime = lifetime;
        _serverText = _server = backend.Source.Server;
        ConnectCommand = new RelayCommand(() => _ = ConnectAsync(ServerText, Database), () => !IsLoading && !string.IsNullOrWhiteSpace(ServerText));
    }

    /// <summary>Raised when the target or its schemas change: the names must be checked again.</summary>
    public event EventHandler? Changed;

    public RelayCommand ConnectCommand { get; }

    /// <summary>The instance as typed; it is used once connected.</summary>
    public string ServerText { get => _serverText; set => Set(ref _serverText, value?.Trim() ?? string.Empty); }

    public ObservableCollection<string> Databases { get; } = new();

    public ObservableCollection<string> Schemas { get; } = new();

    /// <summary>The filegroups of the target database, "(default filegroup)" first.</summary>
    public ObservableCollection<string> Filegroups { get; } = new() { Core.Sql.TableStorage.DefaultFilegroup };

    public string? Database
    {
        get => _database;
        set
        {
            if (!Set(ref _database, value) || _suspendDatabaseChange) return;
            Raise(nameof(Target));
            Raise(nameof(IsSource));
            _ = LoadSchemasAsync();
        }
    }

    public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }

    /// <summary>What happened (instance unreachable...); null when all is well.</summary>
    public string? Status { get => _status; private set => Set(ref _status, value); }

    /// <summary>The target chosen; null until a database is.</summary>
    public RestoreTarget? Target => Database is null ? null : new RestoreTarget(_server, Database);

    /// <summary>The target is the source's database (a suffix is then required).</summary>
    public bool IsSource => Target is null || Target.Equals(_backend.Source);

    /// <summary>Lists the databases of the source instance and selects the source database.</summary>
    public Task InitializeAsync() => ConnectAsync(_backend.Source.Server, _backend.Source.Database);

    private async Task ConnectAsync(string server, string? keepDatabase)
    {
        IsLoading = true;
        Status = $"Connecting to {server}...";
        try
        {
            IReadOnlyList<string> databases = await _backend.ListDatabasesAsync(server, _lifetime);
            _server = server;
            _suspendDatabaseChange = true;
            Databases.Clear();
            foreach (string d in databases) Databases.Add(d);
            Database = databases.FirstOrDefault(d => string.Equals(d, keepDatabase, StringComparison.OrdinalIgnoreCase))
                ?? databases.FirstOrDefault(d => string.Equals(d, _backend.Source.Database, StringComparison.OrdinalIgnoreCase))
                ?? databases.FirstOrDefault();
            _suspendDatabaseChange = false;
            Raise(nameof(Target));
            Raise(nameof(IsSource));
            Status = databases.Count == 0 ? $"No database of {server} can be written to." : null;
            await LoadSchemasAsync();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Status = $"Cannot connect to {server} with Windows authentication: {ex.Message}";
        }
        finally
        {
            _suspendDatabaseChange = false;
            IsLoading = false;
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }

    private async Task LoadSchemasAsync()
    {
        RestoreTarget? target = Target;
        Schemas.Clear();
        while (Filegroups.Count > 1) Filegroups.RemoveAt(1);
        if (target is null)
        {
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }

        try
        {
            foreach (string schema in await _backend.ListSchemasAsync(target, _lifetime)) Schemas.Add(schema);
            foreach (string filegroup in await _backend.ListFilegroupsAsync(target, _lifetime)) Filegroups.Add(filegroup);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            Status = $"Cannot read the schemas of {target.Database}: {ex.Message}";
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool HasSchema(string schema) => Schemas.Any(s => string.Equals(s, schema, StringComparison.OrdinalIgnoreCase));

    public bool HasFilegroup(string filegroup) => Filegroups.Any(f => string.Equals(f, filegroup, StringComparison.OrdinalIgnoreCase));
}
