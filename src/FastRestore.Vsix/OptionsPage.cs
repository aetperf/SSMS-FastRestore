using System;
using System.ComponentModel;
using System.IO;
using Microsoft.VisualStudio.Shell;

namespace FastRestore.Vsix;

/// <summary>Tools › Options › FastRestore › General.</summary>
public sealed class OptionsPage : DialogPage
{
    [Category("FastTransfer")]
    [DisplayName("FastTransfer.exe")]
    [Description("Full path of FastTransfer.exe (1.1.0 or later). Empty: %FASTTRANSFER_HOME%\\FastTransfer.exe, then C:\\Program Files\\FastTransfer\\FastTransfer.exe.")]
    public string FastTransferPath { get; set; } = string.Empty;

    [Category("FastTransfer")]
    [DisplayName("Licence file")]
    [Description("Full path of the FastTransfer licence (with its ADBC driver block). Empty: FastTransfer.lic next to FastTransfer.exe.")]
    public string LicensePath { get; set; } = string.Empty;

    [Category("FastTransfer")]
    [DisplayName("ArpeMSBackup driver (catalog)")]
    [Description("Full path of arpemsbackup_adbc_driver.dll 0.4.0 or later, used to list the tables of a backup. Empty: the driver bundled with FastTransfer.")]
    public string CatalogDriverPath { get; set; } = string.Empty;

    [Category("Security")]
    [DisplayName("Allow an unsigned FastTransfer")]
    [Description("Run a FastTransfer.exe without a valid digital signature. Only for development builds of FastTransfer.")]
    public bool AllowUnsignedFastTransfer { get; set; }

    [Category("Security")]
    [DisplayName("Expected publisher")]
    [Description("The subject of the certificate that signed FastTransfer.exe must contain this text. Empty: \"Architecture & Performance\", the publisher of the FastTransfer releases.")]
    public string ExpectedPublisher { get; set; } = string.Empty;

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
