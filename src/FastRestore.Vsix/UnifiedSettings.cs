using System;
using System.Linq;
using System.Reflection;
using Microsoft.VisualStudio.Shell;

namespace FastRestore.Vsix;

/// <summary>
/// Opens Tools › Options of SSMS 22 (Unified Settings) at a category. <c>ShowOptionPage</c> opens the classic dialog,
/// where the FastRestore page is hidden since it is in Unified Settings (FastRestore.registration.json). The shell's
/// controller is internal (<c>Microsoft.Internal.VisualStudio.Interop</c>, no package to compile against): reached by
/// reflection, like the SSMS members (SsmsApi).
/// </summary>
internal static class UnifiedSettings
{
    private const string InteropAssembly = "Microsoft.Internal.VisualStudio.Interop";
    private const string Namespace = "Microsoft.Internal.VisualStudio.Shell.Interop.";

    /// <returns>False when this shell has no Unified Settings (SSMS 20) or the controller cannot be reached.</returns>
    public static bool Show(IServiceProvider services, string categoryMoniker, OutputLog log)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            Assembly interop = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == InteropAssembly)
                               ?? Assembly.Load(InteropAssembly);
            Type? serviceType = interop.GetType(Namespace + "SVsUnifiedSettingsUiController");
            Type? controllerType = interop.GetType(Namespace + "IVsUnifiedSettingsUiController2");
            MethodInfo? show = controllerType?.GetMethod("ShowUnifiedSettingsDialog", new[] { typeof(string[]) });
            object? controller = serviceType is null ? null : services.GetService(serviceType);
            if (show is null || controller is null || !controllerType!.IsInstanceOfType(controller))
            {
                log.Write("Unified Settings not available: the classic options dialog opens instead.");
                return false;
            }

            show.Invoke(controller, new object[] { new[] { categoryMoniker } });
            return true;
        }
        catch (Exception ex)
        {
            log.Write("Unified Settings: " + (ex is TargetInvocationException { InnerException: { } inner } ? inner.Message : ex.Message));
            return false;
        }
    }

#if !SSMS20
    /// <summary>
    /// The reader of the settings' effective values. Tools › Options of SSMS 22 keeps them in its own store
    /// (settings.json); the migration of FastRestore.registration.json only copies the legacy values in, once: a value
    /// set there never reaches the DialogPage. The service id is internal, the manager it returns is public.
    /// </summary>
    /// <returns>Null when this shell has no Unified Settings or the service cannot be reached.</returns>
    public static Microsoft.VisualStudio.Utilities.UnifiedSettings.ISettingsReader? Reader(IServiceProvider services, OutputLog log)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            Assembly interop = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == InteropAssembly)
                               ?? Assembly.Load(InteropAssembly);
            Type? serviceType = interop.GetType(Namespace + "SVsUnifiedSettingsManager");
            if (serviceType is not null && services.GetService(serviceType) is Microsoft.VisualStudio.Utilities.UnifiedSettings.ISettingsManager manager)
                return manager.GetReader();

            log.Write("Unified Settings manager not available: the FastRestore options are read from the Settings Manager.");
            return null;
        }
        catch (Exception ex)
        {
            log.Write("Unified Settings manager: " + ex.Message);
            return null;
        }
    }
#endif
}
