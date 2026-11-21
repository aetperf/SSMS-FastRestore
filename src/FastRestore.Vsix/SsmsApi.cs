using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using FastRestore.Core;

namespace FastRestore.Vsix;

/// <summary>
/// Reflection access to the SSMS members listed in <see cref="SsmsContract"/>, in the assemblies of the running SSMS.
/// Everything is resolved once at start: a member that a future SSMS renames is reported by <see cref="TryCreate"/>
/// and the menus stay off, instead of failing later.
/// </summary>
internal sealed class SsmsApi
{
    private const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    private readonly MethodInfo _getSelectedNodes;
    private readonly PropertyInfo _navigationContext;
    private readonly PropertyInfo _connection;

    private SsmsApi(Type serviceType, MethodInfo getSelectedNodes, PropertyInfo navigationContext, PropertyInfo connection, string version)
    {
        ObjectExplorerServiceType = serviceType;
        _getSelectedNodes = getSelectedNodes;
        _navigationContext = navigationContext;
        _connection = connection;
        Version = version;
    }

    public Type ObjectExplorerServiceType { get; }

    /// <summary>File version of SqlWorkbench.Interfaces.dll (22.x for SSMS 22).</summary>
    public string Version { get; }

    public static SsmsApi? TryCreate(out string error)
    {
        var missing = new List<string>();
        Assembly? interfaces = FindAssembly(SsmsContract.InterfacesAssembly);
        if (interfaces is null)
        {
            error = $"assembly {SsmsContract.InterfacesAssembly} not found";
            return null;
        }

        Type? serviceType = interfaces.GetType(SsmsContract.ObjectExplorerService);
        Type? nodeContext = interfaces.GetType(SsmsContract.NodeContext);
        MethodInfo? getSelectedNodes = serviceType?.GetMethod(SsmsContract.GetSelectedNodes);
        PropertyInfo? navigationContext = nodeContext?.GetProperty(SsmsContract.NavigationContextProperty);
        PropertyInfo? connection = nodeContext?.GetProperty(SsmsContract.ConnectionProperty);

        if (serviceType is null) missing.Add(SsmsContract.ObjectExplorerService);
        if (nodeContext is null) missing.Add(SsmsContract.NodeContext);
        if (serviceType is not null && (getSelectedNodes is null || getSelectedNodes.GetParameters().Length != 2))
            missing.Add($"{SsmsContract.ObjectExplorerService}.{SsmsContract.GetSelectedNodes}(out int, out INodeInformation[])");
        if (nodeContext is not null && navigationContext is null) missing.Add($"{SsmsContract.NodeContext}.{SsmsContract.NavigationContextProperty}");
        if (nodeContext is not null && connection is null) missing.Add($"{SsmsContract.NodeContext}.{SsmsContract.ConnectionProperty}");

        if (missing.Count > 0)
        {
            error = "SSMS members not found: " + string.Join(", ", missing);
            return null;
        }

        error = string.Empty;
        return new SsmsApi(serviceType!, getSelectedNodes!, navigationContext!, connection!, FileVersion(interfaces));
    }

    public TreeView? GetTree(object objectExplorerService) =>
        objectExplorerService.GetType().GetProperty(SsmsContract.TreeProperty, Instance | BindingFlags.IgnoreCase)
            ?.GetValue(objectExplorerService, null) as TreeView;

    public IReadOnlyList<object> GetSelectedNodes(object objectExplorerService)
    {
        object?[] arguments = { 0, null };
        _getSelectedNodes.Invoke(objectExplorerService, arguments);
        return arguments[1] is Array nodes ? nodes.Cast<object>().Where(n => n is not null).ToArray() : Array.Empty<object>();
    }

    public string? GetNavigationContext(object node) => _navigationContext.GetValue(node, null) as string;

    /// <summary>The node's <c>SqlConnectionInfo</c>, read into a <see cref="NodeConnection"/>.</summary>
    public NodeConnection? GetConnection(object node)
    {
        object? info = _connection.GetValue(node, null);
        return info is null ? null : NodeConnection.FromSqlConnectionInfo(info);
    }

    internal static Assembly? FindAssembly(string name)
    {
        Assembly? loaded = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => string.Equals(a.GetName().Name, name, StringComparison.OrdinalIgnoreCase));
        if (loaded is not null) return loaded;
        try
        {
            // Not loaded yet: SSMS probes its own directory for it.
            return Assembly.Load(new AssemblyName(name));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string FileVersion(Assembly assembly)
    {
        try
        {
            return FileVersionInfo.GetVersionInfo(assembly.Location).FileVersion ?? "?";
        }
        catch (Exception)
        {
            return "?";
        }
    }
}
