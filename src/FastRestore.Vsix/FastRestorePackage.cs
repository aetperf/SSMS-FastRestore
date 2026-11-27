using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.VisualStudio.Shell;
using Task = System.Threading.Tasks.Task;

namespace FastRestore.Vsix;

[PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
[InstalledProductRegistration("SSMS FastRestore", "Restore single tables from SQL Server backups with FastTransfer.", "0.2.1")]
[Guid(PackageGuidString)]
[ProvideAutoLoad(ObjectExplorerToolWindowGuid, PackageAutoLoadFlags.BackgroundLoad)]
#if SSMS20
[ProvideOptionPage(typeof(OptionsPage), "FastRestore", "General", 0, 0, true)]
#else
// SSMS 22 shows the settings of FastRestore.registration.json in its own options instead of a link to this page.
[ProvideOptionPage(typeof(OptionsPage), "FastRestore", "General", 0, 0, true, IsInUnifiedSettings = true, UnifiedSettingsCategoryMoniker = "fastRestore.general")]
[ProvideSettingsManifest(PackageRelativeManifestFile = "FastRestore.registration.json")]
#endif
public sealed class FastRestorePackage : AsyncPackage
{
    public const string PackageGuidString = "c8e89019-f5a6-4062-a807-ddafd36de670";

    /// <summary>UI context of the Object Explorer tool window: the package loads when Object Explorer does.</summary>
    private const string ObjectExplorerToolWindowGuid = "d114938f-591c-46cf-a785-500a82d97410";

    private ObjectExplorerMenu? _menu;

    protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
    {
        await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

        var log = new OutputLog(this);
        string version = typeof(FastRestorePackage).Assembly.GetName().Version?.ToString() ?? "?";

        SsmsApi? ssms = SsmsApi.TryCreate(out string error);
        if (ssms is null)
        {
            log.Write($"SSMS FastRestore {version}: this SSMS is not supported ({error}). The FastRestore menus are off.");
            return;
        }

        log.Write($"SSMS FastRestore {version} loaded in SSMS {ssms.Version}.");

        object? objectExplorer = GetService(ssms.ObjectExplorerServiceType);
        if (objectExplorer is null)
        {
            log.Write("Object Explorer service not found: the FastRestore menus are off.");
            return;
        }

        _menu = new ObjectExplorerMenu(this, ssms, objectExplorer, log);
        _menu.Attach();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _menu?.Detach();
        base.Dispose(disposing);
    }
}
