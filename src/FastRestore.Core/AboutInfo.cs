using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using FastRestore.Core.FastTransfer;

namespace FastRestore.Core;

/// <summary>
/// What the About window shows and "Copy diagnostics" copies: the versions of FastRestore, SSMS, .NET and Windows,
/// the FastTransfer found (path, version, signature, license) and its backup driver. Never a server nor a database
/// name; in the diagnostics, the user's folders become <c>%LOCALAPPDATA%</c>, <c>%USERPROFILE%</c>...
/// </summary>
public sealed class AboutInfo
{
    public const string RepositoryUrl = "https://github.com/aetperf/SSMS-FastRestore";

    public const string LicenseUrl = RepositoryUrl + "/blob/main/LICENSE";

    public const string LicenseName = "Apache-2.0";

    public const string FastTransferUrl = "https://fasttransfer.arpe.io";

    public const string CommercialNotice =
        "FastTransfer and the ADBC drivers are commercial components under a separate license, not included in FastRestore.";

    /// <summary>The informational version of the extension: <c>0.1.0</c>, <c>0.2.0-rc.1+3f2a1b0</c>.</summary>
    public string ExtensionVersion { get; set; } = "?";

    /// <summary>The version of the VSIX manifest installed; null when it cannot be read.</summary>
    public string? PackageVersion { get; set; }

    /// <summary>The SSMS the build is for: <c>SSMS 21/22</c>, <c>SSMS 20</c>.</summary>
    public string Build { get; set; } = string.Empty;

    public string SsmsVersion { get; set; } = "?";

    /// <summary><c>.NET Framework 4.8.9310.0, 64-bit</c>.</summary>
    public string Runtime { get; set; } = string.Empty;

    /// <summary><c>Microsoft Windows 10.0.26300 (X64)</c>.</summary>
    public string Windows { get; set; } = string.Empty;

    /// <summary>The option "Indexing of compressed backups": FastIndex or FullRead.</summary>
    public string? Indexing { get; set; }

    /// <summary>FastTransfer.exe as configured or found; null when none is set.</summary>
    public string? FastTransferPath { get; set; }

    public bool FastTransferFound { get; set; }

    public Version? FastTransferVersion { get; set; }

    /// <summary>Valid Authenticode signature; null when not checked (no FastTransfer.exe).</summary>
    public bool? SignatureValid { get; set; }

    /// <summary>The subject of the signing certificate, when signed.</summary>
    public string? Signer { get; set; }

    /// <summary>The option "Allow an unsigned FastTransfer" (development builds).</summary>
    public bool UnsignedAllowed { get; set; }

    /// <summary>The license file found; null when none.</summary>
    public string? LicensePath { get; set; }

    /// <summary>The ArpeMSBackup driver bundled with FastTransfer; null when not found.</summary>
    public string? DriverPath { get; set; }

    /// <summary>The first 12 hex digits of the driver's SHA-256: its DLL carries no version.</summary>
    public string? DriverHash { get; set; }

    /// <summary>Why FastRestore cannot use this FastTransfer; null when it can.</summary>
    public string? Problem { get; set; }

    /// <summary>Folders replaced in the diagnostics, longest first: (path, name), e.g. (<c>C:\Users\x\AppData\Local</c>, <c>%LOCALAPPDATA%</c>).</summary>
    public IReadOnlyList<KeyValuePair<string, string>> PrivateFolders { get; set; } = Array.Empty<KeyValuePair<string, string>>();

    /// <summary>The Windows user name, replaced by <c>&lt;user&gt;</c> in the diagnostics.</summary>
    public string? UserName { get; set; }

    public string SignatureText
    {
        get
        {
            if (SignatureValid is not bool valid) return "not checked (FastTransfer.exe not found)";
            if (!valid) return UnsignedAllowed ? "no valid signature: allowed by the FastRestore options (development build)" : "no valid signature: refused";
            IReadOnlyCollection<string> organizations = FastTransferTrust.Organizations(Signer);
            return organizations.Contains(FastTransferTrust.Publisher, StringComparer.Ordinal)
                ? $"valid, signed by {FastTransferTrust.Publisher}"
                : $"signed by \"{(organizations.Count > 0 ? string.Join(", ", organizations) : Signer)}\", not by {FastTransferTrust.Publisher}: refused";
        }
    }

    /// <summary>The lines of the window, (label, value); paths as they are.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Lines()
    {
        var lines = new List<KeyValuePair<string, string>>
        {
            new("SSMS FastRestore", ExtensionVersion + (PackageVersion is null ? string.Empty : $" (VSIX {PackageVersion})") + (Build.Length > 0 ? $", build for {Build}" : string.Empty)),
            new("SSMS", SsmsVersion),
            new(".NET", Runtime),
            new("Windows", Windows),
        };
        if (Indexing is not null) lines.Add(new("Backup indexing", Indexing));
        lines.Add(new("FastTransfer", FastTransferPath is null ? "not set" : FastTransferPath + (FastTransferFound ? string.Empty : " (not found)")));
        if (FastTransferFound)
        {
            lines.Add(new("FastTransfer version", FastTransferVersion?.ToString() ?? "unknown"));
            lines.Add(new("FastTransfer Signature", SignatureText));
            lines.Add(new("FastTransfer License", LicensePath is null ? "not found" : "found: " + LicensePath));

            // The file name only: the folder it was taken out to says nothing useful.
            lines.Add(new("ArpeMSBackup driver", DriverPath is null
                ? "not found"
                : System.IO.Path.GetFileName(DriverPath) + (DriverHash is null ? string.Empty : $" (SHA-256 {DriverHash})")));
        }

        if (Problem is not null) lines.Add(new("Problem", Problem));
        return lines;
    }

    /// <summary>The text of "Copy diagnostics": the lines, the user's folders and name replaced.</summary>
    public string Diagnostics()
    {
        var text = new StringBuilder();
        text.AppendLine("SSMS FastRestore diagnostics");
        IReadOnlyList<KeyValuePair<string, string>> lines = Lines();
        int width = lines.Max(l => l.Key.Length);
        foreach (KeyValuePair<string, string> line in lines) text.Append(line.Key.PadRight(width)).Append(" : ").AppendLine(Anonymize(line.Value));
        return text.ToString();
    }

    public string Anonymize(string text)
    {
        foreach (KeyValuePair<string, string> folder in PrivateFolders.Where(f => !string.IsNullOrEmpty(f.Key)).OrderByDescending(f => f.Key.Length))
            text = Regex.Replace(text, Regex.Escape(folder.Key.TrimEnd('\\')), folder.Value.Replace("$", "$$"), RegexOptions.IgnoreCase);
        if (!string.IsNullOrEmpty(UserName) && UserName!.Length >= 2)
            text = Regex.Replace(text, @"(?<=\\)" + Regex.Escape(UserName) + @"(?=\\|$)", "<user>", RegexOptions.IgnoreCase);
        return text;
    }

    /// <summary>An informational version without its build metadata: <c>0.2.0-rc.1+3f2a1b0…</c> → <c>0.2.0-rc.1</c>.</summary>
    public static string WithoutBuild(string version)
    {
        int plus = version.IndexOf('+');
        return plus > 0 ? version.Substring(0, plus) : version;
    }

    /// <summary>
    /// The version of an installed VSIX manifest: <c>&lt;Identity ... Version="0.1.0"&gt;</c> (VSIX v2, SSMS 21/22) or
    /// <c>&lt;Version&gt;0.1.0&lt;/Version&gt;</c> (VSIX v1, SSMS 20); null when there is none.
    /// </summary>
    public static string? ManifestVersion(string? manifest)
    {
        if (string.IsNullOrEmpty(manifest)) return null;
        Match identity = Regex.Match(manifest, @"<Identity\b[^>]*\bVersion=""([^""]+)""");
        if (identity.Success) return identity.Groups[1].Value;
        Match version = Regex.Match(manifest, @"<Version>\s*([^<\s]+)\s*</Version>");
        return version.Success ? version.Groups[1].Value : null;
    }
}
