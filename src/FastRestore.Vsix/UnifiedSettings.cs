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
}
