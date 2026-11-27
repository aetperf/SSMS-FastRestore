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
    [DisplayName("License file")]
    [Description("Full path of the FastTransfer license (with its ADBC driver block). Empty: FastTransfer.lic next to FastTransfer.exe.")]
    public string LicensePath { get; set; } = string.Empty;

    [Category("Security")]
    [DisplayName("Allow an unsigned FastTransfer")]
    [Description("Run a FastTransfer.exe without a valid digital signature of Architecture & Performance. Only for development builds of FastTransfer.")]
    public bool AllowUnsignedFastTransfer { get; set; }

#if !SSMS20
    // The monikers of FastRestore.registration.json.
    internal const string FastTransferPathMoniker = "fastRestore.general.fastTransferPath";
    internal const string LicensePathMoniker = "fastRestore.general.licensePath";
    internal const string AllowUnsignedMoniker = "fastRestore.general.allowUnsignedFastTransfer";

    /// <summary>
    /// SSMS 22: the values of Tools › Options (Unified Settings), which this page's storage does not see; a value that
    /// cannot be read keeps the one of the Settings Manager.
    /// </summary>
    internal void LoadFromUnifiedSettings(IServiceProvider services, OutputLog log)
    {
        Microsoft.VisualStudio.Shell.ThreadHelper.ThrowIfNotOnUIThread();
        Microsoft.VisualStudio.Utilities.UnifiedSettings.ISettingsReader? reader = UnifiedSettings.Reader(services, log);
        if (reader is null) return;
        FastTransferPath = Read(reader, FastTransferPathMoniker, FastTransferPath, log) ?? string.Empty;
        LicensePath = Read(reader, LicensePathMoniker, LicensePath, log) ?? string.Empty;
        AllowUnsignedFastTransfer = Read(reader, AllowUnsignedMoniker, AllowUnsignedFastTransfer, log);
        log.Write($"Options (Tools > Options): FastTransfer.exe '{FastTransferPath}', license '{LicensePath}', unsigned allowed {AllowUnsignedFastTransfer}.");
    }

    private static T Read<T>(Microsoft.VisualStudio.Utilities.UnifiedSettings.ISettingsReader reader, string moniker, T current, OutputLog log)
    {
        try
        {
            var value = reader.GetValue<T>(moniker, Microsoft.VisualStudio.Utilities.UnifiedSettings.SettingReadOptions.NoRequirements);
            if (value.Outcome == Microsoft.VisualStudio.Utilities.UnifiedSettings.SettingRetrievalOutcome.Success) return value.Value;
            log.Write($"Unified Settings {moniker}: {value.Outcome} {value.Message}".TrimEnd());
        }
        catch (Exception ex)
        {
            log.Write($"Unified Settings {moniker}: {ex.Message}");
        }

        return current;
    }
#endif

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
