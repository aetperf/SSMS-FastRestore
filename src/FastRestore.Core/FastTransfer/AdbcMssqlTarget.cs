using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace FastRestore.Core.FastTransfer;

/// <summary>
/// The rows per <c>INSERT BULK</c> sub-batch of the <c>adbc_mssql</c> target. FastTransfer ignores <c>--batchsize</c> with an
/// <c>adbc_*</c> target: the ArpeMSSQL driver sizes its sub-batches (<c>arpemssql.bulk_batch_size</c>, 1,000,000 by default),
/// and FastTransfer passes the <c>arpemssql.bulk_*</c> keys of <c>--targetconnectstring</c> to the ingest statement.
/// </summary>
public static class BulkBatch
{
    public const int Default = 1_000_000;

    public const int Maximum = 100_000_000;

    /// <summary>Below this, a bulk loaded batch goes to the delta store of a columnstore, not to a compressed rowgroup.</summary>
    public const int ColumnstoreCompressedMinimum = 102_400;

    /// <summary>The batch size typed (spaces and group separators allowed), or the problem with it.</summary>
    public static int? Parse(string? text, out string? problem)
    {
        problem = null;
        string digits = Regex.Replace(text ?? string.Empty, @"[\s,.  ']", string.Empty);
        if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int value) || value < 1 || value > Maximum)
        {
            problem = $"The batch size must be a number of rows from 1 to {Maximum:N0}.";
            return null;
        }

        return value;
    }

    public static string Format(int rows) => rows.ToString("N0", CultureInfo.CurrentCulture);
}

/// <summary>
/// <c>--targetconnectstring</c> for an <c>adbc_mssql</c> target with Windows authentication, as FastTransfer builds it from
/// <c>--targetserver</c> / <c>--targetdatabase</c> / <c>--targettrusted</c> (its AdbcDiscreteOptions), plus driver options.
/// </summary>
public static class AdbcMssqlTarget
{
    private static readonly Regex HostPort = new(@"^(?<host>\[[^\]]+\]|[^:,\[\]]+)(?:[:,](?<port>\d{1,5}))?$", RegexOptions.CultureInvariant);

    public const string ApplicationName = "FastRestore";

    public static string ConnectString(string server, string database, int bulkBatchSize)
    {
        var parts = new List<string>();
        void Add(string key, string? value)
        {
            if (!string.IsNullOrEmpty(value)) parts.Add(key + "=" + Quote(value!));
        }

        server = (server ?? string.Empty).Trim();
        if (server.IndexOf('\\') >= 0)
        {
            Add("adbc.arpemssql.server", server); // named instance: the driver asks SQL Browser for the port
        }
        else
        {
            Match m = HostPort.Match(server);
            Add("adbc.arpemssql.server", m.Success ? m.Groups["host"].Value : server);
            if (m.Success && m.Groups["port"].Success) Add("adbc.arpemssql.port", m.Groups["port"].Value);
        }

        Add("adbc.arpemssql.database", database);
        Add("adbc.arpemssql.trusted", "true");
        Add("adbc.arpemssql.encrypt", "true");
        Add("adbc.arpemssql.trust_server_cert", "true");
        Add("adbc.arpemssql.app_name", ApplicationName);
        Add("arpemssql.bulk_batch_size", bulkBatchSize.ToString(CultureInfo.InvariantCulture));
        return string.Join(";", parts);
    }

    /// <summary>FastTransfer's quoting (AdbcConnString.Quote): a value with ';', or starting with a quote or a space, is quoted.</summary>
    public static string Quote(string value)
    {
        bool needs = value.Length > 0 &&
            (value.IndexOf(';') >= 0 || value[0] == '"' || value[0] == '\'' || char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[value.Length - 1]));
        if (!needs) return value;
        return value.IndexOf('"') >= 0 && value.IndexOf('\'') < 0
            ? "'" + value + "'"
            : "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
