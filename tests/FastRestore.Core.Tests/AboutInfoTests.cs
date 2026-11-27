using System;
using System.Collections.Generic;
using FastRestore.Core;
using Xunit;

namespace FastRestore.Core.Tests;

public class AboutInfoTests
{
    private static AboutInfo Sample() => new()
    {
        ExtensionVersion = "0.2.0-rc.1",
        PackageVersion = "0.2.0",
        Build = "SSMS 21/22",
        SsmsVersion = "22.11.12306.390",
        Runtime = ".NET Framework 4.8.9310.0, 64-bit",
        Windows = "Microsoft Windows 10.0.26300 (X64)",
        FastTransferPath = @"C:\Users\jdoe\Tools\FastTransfer\FastTransfer.exe",
        FastTransferFound = true,
        FastTransferVersion = new Version(1, 1, 1, 0),
        SignatureValid = true,
        Signer = "CN=Architecture & Performance, O=Architecture & Performance, L=Lyon, C=FR",
        LicensePath = @"C:\Users\jdoe\Tools\FastTransfer\FastTransfer.lic",
        DriverPath = @"C:\Users\jdoe\AppData\Local\FastRestore\drivers\Z9InHszQwBNL\arpemsbackup_adbc_driver.dll",
        DriverHash = "1a2b3c4d5e6f",
        PrivateFolders = new[]
        {
            new KeyValuePair<string, string>(@"C:\Users\jdoe", "%USERPROFILE%"),
            new KeyValuePair<string, string>(@"C:\Users\jdoe\AppData\Local\", "%LOCALAPPDATA%"),
        },
        UserName = "jdoe",
    };

    [Fact]
    public void Diagnostics_replace_the_users_folders_and_name()
    {
        string text = Sample().Diagnostics();
        Assert.StartsWith("SSMS FastRestore diagnostics", text);
        Assert.Contains("SSMS FastRestore       : 0.2.0-rc.1 (VSIX 0.2.0), build for SSMS 21/22", text);
        Assert.Contains(@"FastTransfer           : %USERPROFILE%\Tools\FastTransfer\FastTransfer.exe", text);
        Assert.Contains("FastTransfer Signature : valid, signed by Architecture & Performance", text);
        Assert.Contains(@"FastTransfer License   : found: %USERPROFILE%\Tools\FastTransfer\FastTransfer.lic", text);

        // The driver: its file name and hash, not the folder it was taken out to.
        Assert.Contains("ArpeMSBackup driver    : arpemsbackup_adbc_driver.dll (SHA-256 1a2b3c4d5e6f)", text);
        Assert.DoesNotContain(@"drivers\", text);
        Assert.DoesNotContain("jdoe", text, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("0.1.0+1b5e239dd675531f5fb1682c16e9396c5d5eeff9", "0.1.0")]
    [InlineData("0.2.0-rc.1+3f2a1b0", "0.2.0-rc.1")]
    [InlineData("0.2.0", "0.2.0")]
    public void The_version_drops_its_build_metadata(string informational, string expected) => Assert.Equal(expected, AboutInfo.WithoutBuild(informational));

    [Fact]
    public void The_user_name_alone_in_a_path_is_replaced()
    {
        AboutInfo info = Sample();
        info.PrivateFolders = Array.Empty<KeyValuePair<string, string>>();
        Assert.Equal(@"D:\Users\<user>\FastTransfer.exe and jdoes\x", info.Anonymize(@"D:\Users\JDOE\FastTransfer.exe and jdoes\x"));
    }

    [Theory]
    [InlineData(false, false, "no valid signature: refused")]
    [InlineData(false, true, "no valid signature: allowed by the FastRestore options (development build)")]
    public void Unsigned(bool valid, bool allowed, string expected)
    {
        AboutInfo info = Sample();
        info.SignatureValid = valid;
        info.UnsignedAllowed = allowed;
        Assert.Equal(expected, info.SignatureText);
    }

    [Fact]
    public void Signed_by_someone_else_is_refused()
    {
        AboutInfo info = Sample();
        info.Signer = "CN=Architecture & Performance, O=Contoso";
        Assert.Equal("signed by \"Contoso\", not by Architecture & Performance: refused", info.SignatureText);
    }

    [Fact]
    public void Without_FastTransfer_only_the_path_and_the_problem()
    {
        var info = new AboutInfo { ExtensionVersion = "0.1.0", SsmsVersion = "22.0", FastTransferPath = null, Problem = "FastTransfer.exe not found: set its location in the FastRestore options." };
        string text = info.Diagnostics();
        Assert.Contains("FastTransfer     : not set", text);
        Assert.Contains("Problem          : FastTransfer.exe not found", text);
        Assert.DoesNotContain("Signature", text);
        Assert.DoesNotContain("License", text);
    }

    [Theory]
    [InlineData("<PackageManifest Version=\"2.0.0\"><Metadata><Identity Id=\"FastRestore.4e7b\" Version=\"0.3.1\" Language=\"en-US\" Publisher=\"ARPE\" /></Metadata></PackageManifest>", "0.3.1")]
    [InlineData("<Vsix Version=\"1.0.0\"><Identifier Id=\"FastRestore\"><Name>SSMS FastRestore</Name><Version>0.3.1</Version><SupportedProducts><VisualStudio Version=\"15.0\" /></SupportedProducts></Identifier></Vsix>", "0.3.1")]
    [InlineData("<nothing />", null)]
    [InlineData(null, null)]
    public void Manifest_version(string? manifest, string? expected) => Assert.Equal(expected, AboutInfo.ManifestVersion(manifest));
}
