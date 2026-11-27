using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace FastRestore.Core.Tests;

/// <summary>
/// SSMS 22 keeps the FastRestore options in Unified Settings: OptionsPage reads them by the monikers of
/// FastRestore.registration.json, and migrates the legacy values by the property names of OptionsPage. A rename on one
/// side only makes a setting silently unreadable.
/// </summary>
public class UnifiedSettingsRegistrationTests
{
    private static string Source(string relative)
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null && !File.Exists(Path.Combine(directory, "FastRestore.slnx"))) directory = Path.GetDirectoryName(directory);
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(directory!, relative));
    }

    [Fact]
    public void OptionsPageMonikersAndPropertiesMatchTheRegistration()
    {
        string registration = Source(Path.Combine("src", "FastRestore.Vsix", "FastRestore.registration.json"));
        string page = Source(Path.Combine("src", "FastRestore.Vsix", "OptionsPage.cs"));

        var registered = Regex.Matches(registration, "\"(fastRestore\\.general\\.\\w+)\"\\s*:\\s*\\{").Cast<Match>().Select(m => m.Groups[1].Value).ToList();
        var read = Regex.Matches(page, "Moniker = \"([^\"]+)\"").Cast<Match>().Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(5, registered.Count);
        Assert.Equal(registered.OrderBy(m => m), read.OrderBy(m => m));

        var migrated = Regex.Matches(registration, "\"path\"\\s*:\\s*\"FastRestore\\.Vsix\\.OptionsPage\\.(\\w+)\"").Cast<Match>().Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(5, migrated.Count);
        foreach (string property in migrated) Assert.Matches($@"public \w+ {property} \{{ get; set; \}}", page);
    }
}
