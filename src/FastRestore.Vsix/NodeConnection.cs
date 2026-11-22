using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FastRestore.Core;

namespace FastRestore.Vsix;

/// <summary>
/// The connection of an Object Explorer node, read from SSMS's <c>SqlConnectionInfo</c>. Queries go through the
/// <c>Microsoft.Data.SqlClient</c> SSMS has loaded, used as a <see cref="DbConnection"/>. The connection string
/// holds the password of a SQL login: it stays in memory and is never logged.
/// </summary>
internal sealed class NodeConnection
{
    private readonly string _connectionString;

    private NodeConnection(string serverName, bool integratedSecurity, string? userName, string authentication, string connectionString)
    {
        ServerName = serverName;
        IntegratedSecurity = integratedSecurity;
        UserName = userName;
        Authentication = authentication;
        _connectionString = connectionString;
    }

    public string ServerName { get; }

    public bool IntegratedSecurity { get; }

    public string? UserName { get; }

    /// <summary>The <c>SqlConnectionInfo.Authentication</c> method, as text (e.g. <c>SqlPassword</c>).</summary>
    public string Authentication { get; }

    public string Describe() =>
        IntegratedSecurity ? "Windows" : string.IsNullOrEmpty(UserName) ? Authentication : $"{Authentication} ({UserName})";

    public static NodeConnection? FromSqlConnectionInfo(object info)
    {
        Type type = info.GetType();
        string? Read(string property) => type.GetProperty(property)?.GetValue(info, null)?.ToString();

        string? connectionString = Read("ConnectionString");
        if (string.IsNullOrEmpty(connectionString)) return null;
        bool.TryParse(Read("UseIntegratedSecurity"), out bool integrated);
        return new NodeConnection(Read("ServerName") ?? string.Empty, integrated, Read("UserName"), Read("Authentication") ?? string.Empty, connectionString!);
    }

    /// <summary>
    /// The same connection settings (encryption, certificate trust, timeouts...) on another instance, with Windows
    /// authentication: a SQL login's password is never carried to another server.
    /// </summary>
    public NodeConnection OnServer(string server)
    {
        var builder = new DbConnectionStringBuilder { ConnectionString = _connectionString };
        builder["Data Source"] = server;
        foreach (string key in new[] { "User ID", "UID", "Password", "PWD", "Authentication", "Initial Catalog", "Database" })
            if (builder.ContainsKey(key)) builder.Remove(key);
        builder["Integrated Security"] = true;
        return new NodeConnection(server, integratedSecurity: true, userName: null, authentication: "Windows", builder.ConnectionString);
    }

    /// <summary>Runs a query returning one value, in <paramref name="database"/> when given.</summary>
    public async Task<object?> ExecuteScalarAsync(string sql, string? database = null, CancellationToken cancellationToken = default, IReadOnlyDictionary<string, object?>? parameters = null)
    {
        using DbConnection connection = Create(database);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using DbCommand command = Command(connection, sql, parameters);
        object? value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is DBNull ? null : value;
    }

    /// <summary>Runs a query and maps each row.</summary>
    public async Task<List<T>> QueryAsync<T>(string sql, IReadOnlyDictionary<string, object?> parameters, Func<IDataRecord, T> map, string? database = null, CancellationToken cancellationToken = default)
    {
        using DbConnection connection = Create(database);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using DbCommand command = Command(connection, sql, parameters);
        using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var rows = new List<T>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) rows.Add(map(reader));
        return rows;
    }

    /// <summary>Runs a batch (DDL...) in <paramref name="database"/>.</summary>
    public async Task ExecuteAsync(string sql, string? database, CancellationToken cancellationToken = default)
    {
        using DbConnection connection = Create(database);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using DbCommand command = Command(connection, sql, null);
        command.CommandTimeout = 0;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static DbCommand Command(DbConnection connection, string sql, IReadOnlyDictionary<string, object?>? parameters)
    {
        DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        if (parameters is not null)
        {
            foreach (KeyValuePair<string, object?> p in parameters)
            {
                DbParameter parameter = command.CreateParameter();
                parameter.ParameterName = p.Key;
                parameter.Value = p.Value ?? DBNull.Value;
                command.Parameters.Add(parameter);
            }
        }

        return command;
    }

    private DbConnection Create(string? database)
    {
        var builder = new DbConnectionStringBuilder { ConnectionString = _connectionString };
        builder["Application Name"] = "SSMS FastRestore";
        if (!string.IsNullOrEmpty(database)) builder["Initial Catalog"] = database;

        Assembly sqlClient = SsmsApi.FindAssembly(SsmsContract.SqlClientAssembly)
            ?? throw new InvalidOperationException($"{SsmsContract.SqlClientAssembly} is not available in this SSMS.");
        Type type = sqlClient.GetType(SsmsContract.SqlConnection, throwOnError: true)!;
        return (DbConnection)Activator.CreateInstance(type, builder.ConnectionString)!;
    }
}
