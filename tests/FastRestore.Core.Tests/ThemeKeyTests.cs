using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using Xunit;

namespace FastRestore.Core.Tests;

/// <summary>
/// A theme key that does not exist ({x:Static platformUI:EnvironmentColors.Foo}) fails only when SSMS loads the window,
/// on its UI thread. Every key the UI uses must exist in Microsoft.VisualStudio.Shell.15.0 (read as metadata).
/// </summary>
public class ThemeKeyTests
{
    private static readonly Dictionary<string, string> Namespaces = new()
    {
        ["EnvironmentColors"] = "Microsoft.VisualStudio.PlatformUI",
        ["CommonControlsColors"] = "Microsoft.VisualStudio.PlatformUI",
        ["VsBrushes"] = "Microsoft.VisualStudio.Shell",
        ["VsResourceKeys"] = "Microsoft.VisualStudio.Shell",
    };

    [Fact]
    public void Every_theme_key_exists()
    {
        string root = RepositoryRoot();
        string? shell = ShellAssembly();
        Assert.True(shell is not null, "Microsoft.VisualStudio.Shell.15.0.dll not found in the NuGet cache: build the VSIX project first.");

        AssertKeysIn(shell!, UsedKeys(root));
    }

    /// <summary>The shells of the SSMS installed here: SSMS 20 (Visual Studio 2017 shell) has fewer keys than the SDK.</summary>
    public static IEnumerable<object[]> InstalledShells() => new[]
        {
            @"C:\Program Files\Microsoft SQL Server Management Studio 22\Release\Common7\IDE\PublicAssemblies\Microsoft.VisualStudio.Shell.15.0.dll",
            @"C:\Program Files (x86)\Microsoft SQL Server Management Studio 20\Common7\IDE\PublicAssemblies\Microsoft.VisualStudio.Shell.15.0.dll",
        }
        .Select(path => new object[] { path });

    [Theory]
    [MemberData(nameof(InstalledShells))]
    public void Every_theme_key_exists_in_the_installed_SSMS(string shell)
    {
        if (!File.Exists(shell)) return; // that SSMS is not installed here
        AssertKeysIn(shell, UsedKeys(RepositoryRoot()));
    }

    private static SortedSet<string> UsedKeys(string root)
    {
        var used = new SortedSet<string>();
        var pattern = new Regex(@"\b(EnvironmentColors|CommonControlsColors|VsBrushes|VsResourceKeys)\.(\w+)");
        foreach (string file in Directory.GetFiles(Path.Combine(root, "src", "FastRestore.UI"), "*.*", SearchOption.TopDirectoryOnly)
                     .Where(f => f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (Match m in pattern.Matches(File.ReadAllText(file))) used.Add($"{Namespaces[m.Groups[1].Value]}.{m.Groups[1].Value}.{m.Groups[2].Value}");
        }

        Assert.NotEmpty(used);
        return used;
    }

    private static void AssertKeysIn(string shell, IEnumerable<string> used)
    {
        HashSet<string> members = ReadMembers(shell);
        var missing = used.Where(k => !members.Contains(k)).ToList();
        Assert.True(missing.Count == 0, $"Theme keys not found in {shell}: " + string.Join(", ", missing));
    }

    private static HashSet<string> ReadMembers(string path)
    {
        var members = new HashSet<string>(StringComparer.Ordinal);
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        MetadataReader reader = pe.GetMetadataReader();
        foreach (TypeDefinitionHandle handle in reader.TypeDefinitions)
        {
            TypeDefinition type = reader.GetTypeDefinition(handle);
            string name = reader.GetString(type.Namespace) + "." + reader.GetString(type.Name);
            foreach (PropertyDefinitionHandle p in type.GetProperties()) members.Add(name + "." + reader.GetString(reader.GetPropertyDefinition(p).Name));
            foreach (FieldDefinitionHandle f in type.GetFields()) members.Add(name + "." + reader.GetString(reader.GetFieldDefinition(f).Name));
        }

        return members;
    }

    private static string? ShellAssembly()
    {
        string packages = Environment.GetEnvironmentVariable("NUGET_PACKAGES")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        string directory = Path.Combine(packages, "microsoft.visualstudio.shell.15.0");
        if (!Directory.Exists(directory)) return null;
        return Directory.GetFiles(directory, "Microsoft.VisualStudio.Shell.15.0.dll", SearchOption.AllDirectories)
            .Where(f => f.Replace('\\', '/').Contains("/lib/net4"))
            .OrderByDescending(f => f, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    private static string RepositoryRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null && !File.Exists(Path.Combine(directory, "FastRestore.slnx"))) directory = Path.GetDirectoryName(directory);
        return directory ?? throw new InvalidOperationException("Repository root not found.");
    }
}
