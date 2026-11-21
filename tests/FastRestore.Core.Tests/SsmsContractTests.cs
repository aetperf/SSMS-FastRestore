using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using FastRestore.Core;
using Xunit;

namespace FastRestore.Core.Tests;

/// <summary>Locates the SSMS whose assemblies the contract tests inspect.</summary>
internal static class SsmsInstallation
{
    public const string Variable = "FASTRESTORE_SSMS_IDE";

    public static string? Ide { get; } = Find();

    private static string? Find()
    {
        string? configured = Environment.GetEnvironmentVariable(Variable);
        if (!string.IsNullOrEmpty(configured)) return Directory.Exists(configured) ? configured : null;
        const string ssms22 = @"C:\Program Files\Microsoft SQL Server Management Studio 22\Release\Common7\IDE";
        return Directory.Exists(ssms22) ? ssms22 : null;
    }
}

/// <summary>A test that needs a local SSMS: skipped where SSMS is not installed (CI).</summary>
public sealed class SsmsFactAttribute : FactAttribute
{
    public SsmsFactAttribute()
    {
        if (SsmsInstallation.Ide is null)
            Skip = $"SSMS is not installed (set {SsmsInstallation.Variable} to its Common7\\IDE directory).";
    }
}

/// <summary>
/// Checks every SSMS member listed in <see cref="SsmsContract"/> against the assemblies of the local SSMS, without
/// loading them (MetadataLoadContext). Run after each SSMS update: a failure names what the extension can no
/// longer find.
/// </summary>
public sealed class SsmsContractTests : IDisposable
{
    private readonly Lazy<MetadataLoadContext> _context = new(Create);

    private MetadataLoadContext Context => _context.Value;

    private static string Ide => SsmsInstallation.Ide!;

    [SsmsFact]
    public void Object_explorer_service_has_GetSelectedNodes()
    {
        Type service = Interfaces().GetType(SsmsContract.ObjectExplorerService, throwOnError: true)!;
        MethodInfo method = service.GetMethod(SsmsContract.GetSelectedNodes)!;
        Assert.NotNull(method);

        ParameterInfo[] parameters = method.GetParameters();
        Assert.Equal(2, parameters.Length);
        Assert.True(parameters[0].IsOut && parameters[0].ParameterType.GetElementType()!.FullName == "System.Int32");
        Assert.True(parameters[1].IsOut && parameters[1].ParameterType.GetElementType()!.IsArray);
    }

    [SsmsFact]
    public void Node_context_has_navigation_context_and_connection()
    {
        Type nodeContext = Interfaces().GetType(SsmsContract.NodeContext, throwOnError: true)!;
        Assert.Equal("System.String", nodeContext.GetProperty(SsmsContract.NavigationContextProperty)?.PropertyType.FullName);
        Assert.NotNull(nodeContext.GetProperty(SsmsContract.ConnectionProperty));
    }

    [SsmsFact]
    public void Node_connection_is_a_SqlConnectionInfo_base_with_the_properties_read()
    {
        Type nodeContext = Interfaces().GetType(SsmsContract.NodeContext, throwOnError: true)!;
        Type connectionType = nodeContext.GetProperty(SsmsContract.ConnectionProperty)!.PropertyType;

        Assembly connectionInfo = Load(SsmsContract.ConnectionInfoAssembly);
        Type sqlConnectionInfo = connectionInfo.GetType(SsmsContract.SqlConnectionInfo, throwOnError: true)!;
        Assert.True(connectionType.IsAssignableFrom(sqlConnectionInfo), $"{sqlConnectionInfo} is not a {connectionType}");

        string[] missing = SsmsContract.SqlConnectionInfoProperties.Where(p => sqlConnectionInfo.GetProperty(p) is null).ToArray();
        Assert.Empty(missing);
    }

    [SsmsFact]
    public void Object_explorer_service_implementation_has_a_Tree_view()
    {
        var implementations = new List<Type>();
        foreach (string path in Directory.GetFiles(Ide, "*.dll", SearchOption.AllDirectories)
                     .Where(p => Path.GetFileName(p).IndexOf("Explorer", StringComparison.OrdinalIgnoreCase) >= 0))
        {
            foreach (Type type in TypesOf(path))
            {
                if (Implements(type, SsmsContract.ObjectExplorerService)) implementations.Add(type);
            }
        }

        Assert.NotEmpty(implementations);
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.IgnoreCase;
        Assert.Contains(implementations, t => IsTreeView(t.GetProperty(SsmsContract.TreeProperty, flags)?.PropertyType));
    }

    [SsmsFact]
    public void SqlClient_connection_is_a_DbConnection_built_from_a_connection_string()
    {
        Type connection = Load(SsmsContract.SqlClientAssembly).GetType(SsmsContract.SqlConnection, throwOnError: true)!;
        Assert.True(InheritsFrom(connection, "System.Data.Common.DbConnection"));
        Assert.Contains(connection.GetConstructors(), c => c.GetParameters() is { Length: 1 } p && p[0].ParameterType.FullName == "System.String");
    }

    private Assembly Interfaces() => Load(SsmsContract.InterfacesAssembly);

    private Assembly Load(string name) => Context.LoadFromAssemblyPath(Path.Combine(Ide, name + ".dll"));

    private IEnumerable<Type> TypesOf(string path)
    {
        Assembly assembly;
        try
        {
            assembly = Context.LoadFromAssemblyPath(path);
        }
        catch (Exception ex) when (ex is BadImageFormatException or FileLoadException)
        {
            return Array.Empty<Type>();
        }

        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(t => t is not null)!;
        }
    }

    /// <summary>False also when a dependency of the type cannot be resolved (types SSMS never uses here).</summary>
    private static bool Implements(Type type, string interfaceName)
    {
        try
        {
            return !type.IsInterface && type.GetInterfaces().Any(i => i.FullName == interfaceName);
        }
        catch (Exception ex) when (ex is FileNotFoundException or TypeLoadException or FileLoadException)
        {
            return false;
        }
    }

    private static bool IsTreeView(Type? type) => type is not null && InheritsFrom(type, "System.Windows.Forms.TreeView");

    private static bool InheritsFrom(Type type, string baseName)
    {
        for (Type? t = type; t is not null; t = t.BaseType)
        {
            if (t.FullName == baseName) return true;
        }

        return false;
    }

    private static MetadataLoadContext Create()
    {
        string framework = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework64\v4.0.30319");
        IEnumerable<string> directories = new[]
        {
            Ide,
            Path.Combine(Ide, "PublicAssemblies"),
            Path.Combine(Ide, "PrivateAssemblies"),
            Path.Combine(Ide, @"Extensions\Application"),
            framework,
            Path.Combine(framework, "WPF"),
        }.Where(Directory.Exists);

        // One path per assembly name: the first directory wins (SSMS's own copy before the framework's).
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string directory in directories)
        {
            foreach (string dll in Directory.GetFiles(directory, "*.dll"))
            {
                string name = Path.GetFileNameWithoutExtension(dll);
                if (!paths.ContainsKey(name)) paths[name] = dll;
            }
        }

        return new MetadataLoadContext(new PathAssemblyResolver(paths.Values), coreAssemblyName: "mscorlib");
    }

    public void Dispose()
    {
        if (_context.IsValueCreated) _context.Value.Dispose();
    }
}
