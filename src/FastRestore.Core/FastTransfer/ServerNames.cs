using System;

namespace FastRestore.Core.FastTransfer;

public static class ServerNames
{
    /// <summary>
    /// The SSMS server name as <c>--targetserver</c> of <c>adbc_mssql</c> takes it (<c>host</c>, <c>host\instance</c>,
    /// <c>host,port</c>): the <c>tcp:</c> prefix dropped, <c>.</c>, <c>(local)</c> and <c>(localdb)</c>-free local
    /// aliases as <c>localhost</c>.
    /// </summary>
    public static string ForFastTransfer(string serverName)
    {
        string name = (serverName ?? string.Empty).Trim();
        if (name.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase)) name = name.Substring(4);

        int separator = name.IndexOfAny(new[] { '\\', ',' });
        string host = separator < 0 ? name : name.Substring(0, separator);
        string rest = separator < 0 ? string.Empty : name.Substring(separator);
        if (host == "." || host.Equals("(local)", StringComparison.OrdinalIgnoreCase)) host = "localhost";
        return host + rest;
    }
}
