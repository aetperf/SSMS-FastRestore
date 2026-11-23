using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell;

namespace FastRestore.Vsix;

/// <summary>
/// Tools › Options › FastRestore › General. The DialogPage keeps the settings in the Settings Manager of SSMS
/// (<c>FastRestore.Vsix.OptionsPage.&lt;property&gt;</c>). SSMS 22 shows them in its own options (Unified Settings,
/// FastRestore.registration.json, kept in sync with these names); SSMS 20 shows this page.
/// </summary>
[Guid(PageGuidString)]
public sealed class OptionsPage : DialogPage
{
    /// <summary>The <c>legacyOptionPageId</c> of FastRestore.registration.json.</summary>
    public const string PageGuidString = "4b3e6f0e-2d1a-4c55-9a7e-8f1f2b6c9d31";

    [Category("FastTransfer")]
    [DisplayName("FastTransfer.exe")]
    [Description("Full path of FastTransfer.exe (1.1.0 or later). Empty: %FASTTRANSFER_HOME%\\FastTransfer.exe, then C:\\Program Files\\FastTransfer\\FastTransfer.exe.")]
    public string FastTransferPath { get; set; } = string.Empty;

    [Category("FastTransfer")]
    [DisplayName("Licence file")]
    [Description("Full path of the FastTransfer licence (with its ADBC driver block). Empty: FastTransfer.lic next to FastTransfer.exe.")]
    public string LicensePath { get; set; } = string.Empty;

    [Category("Security")]
    [DisplayName("Allow an unsigned FastTransfer")]
    [Description("Run a FastTransfer.exe without a valid digital signature of Architecture & Performance. Only for development builds of FastTransfer.")]
    public bool AllowUnsignedFastTransfer { get; set; }

    /// <summary>The configured FastTransfer.exe, or the default locations.</summary>
    public string? ResolveFastTransferPath()
    {
        if (!string.IsNullOrWhiteSpace(FastTransferPath)) return FastTransferPath.Trim().Trim('"');

        string? home = Environment.GetEnvironmentVariable("FASTTRANSFER_HOME");
        if (!string.IsNullOrWhiteSpace(home))
        {
            string candidate = Path.Combine(home, "FastTransfer.exe");
            if (File.Exists(candidate)) return candidate;
        }

        string programFiles = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "FastTransfer", "FastTransfer.exe");
        return File.Exists(programFiles) ? programFiles : null;
    }
}
