namespace FastRestore.Core;

/// <summary>
/// The SSMS members FastRestore uses. The extension does not compile against SSMS: it finds these types and members
/// by reflection in the assemblies SSMS has loaded, so one build runs on several SSMS versions and builds without
/// SSMS installed. The contract tests check every name below against the local SSMS installation.
/// </summary>
public static class SsmsContract
{
    public const string InterfacesAssembly = "SqlWorkbench.Interfaces";
    public const string ConnectionInfoAssembly = "Microsoft.SqlServer.ConnectionInfo";
    public const string SqlClientAssembly = "Microsoft.Data.SqlClient";

    /// <summary>Object Explorer service, asked to the shell with <c>GetService(type)</c>.</summary>
    public const string ObjectExplorerService = "Microsoft.SqlServer.Management.UI.VSIntegration.ObjectExplorer.IObjectExplorerService";

    /// <summary><c>void GetSelectedNodes(out int count, out INodeInformation[] nodes)</c> on the service interface.</summary>
    public const string GetSelectedNodes = "GetSelectedNodes";

    /// <summary>
    /// Non-public property of the service implementation returning the Object Explorer <c>TreeView</c> (WinForms).
    /// </summary>
    public const string TreeProperty = "Tree";

    /// <summary>Base interface of the nodes; its properties are read on the interface, not on the node's class.</summary>
    public const string NodeContext = "Microsoft.SqlServer.Management.UI.VSIntegration.ObjectExplorer.INodeContext";

    public const string NavigationContextProperty = "NavigationContext";
    public const string ConnectionProperty = "Connection";

    public const string SqlConnectionInfo = "Microsoft.SqlServer.Management.Common.SqlConnectionInfo";

    public static readonly string[] SqlConnectionInfoProperties =
    {
        "ServerName",
        "UseIntegratedSecurity",
        "UserName",
        "Authentication",
        "ConnectionString",
    };

    /// <summary>Created from the node's connection string and used through <c>System.Data.Common.DbConnection</c>.</summary>
    public const string SqlConnection = "Microsoft.Data.SqlClient.SqlConnection";
}
