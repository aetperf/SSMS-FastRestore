using System;

namespace FastRestore.Core;

public static class MachineNames
{
    /// <summary>
    /// True when the SQL Server host (<c>SERVERPROPERTY('ComputerNamePhysicalNetBIOS')</c>) is the machine SSMS runs
    /// on. Only the host part is compared, without the domain, ignoring case.
    /// </summary>
    public static bool IsSameMachine(string? sqlServerHost, string? localMachine)
    {
        string a = HostPart(sqlServerHost);
        string b = HostPart(localMachine);
        return a.Length > 0 && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private static string HostPart(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        string trimmed = name!.Trim();
        int dot = trimmed.IndexOf('.');
        return dot < 0 ? trimmed : trimmed.Substring(0, dot);
    }
}
