using System;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace FastRestore.Vsix;

/// <summary>The "FastRestore" pane of the Output window.</summary>
internal sealed class OutputLog
{
    private static readonly Guid PaneGuid = new("7e2773ed-aff1-4a43-ab63-46fbe81ebe20");
    private readonly IVsOutputWindowPane? _pane;

    public OutputLog(IServiceProvider services)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (services.GetService(typeof(SVsOutputWindow)) is IVsOutputWindow output)
        {
            Guid guid = PaneGuid;
            output.CreatePane(ref guid, "FastRestore", fInitVisible: 1, fClearWithSolution: 0);
            if (ErrorHandler.Succeeded(output.GetPane(ref guid, out IVsOutputWindowPane pane))) _pane = pane;
        }
    }

    public void Write(string message)
    {
        _pane?.OutputStringThreadSafe($"{DateTime.Now:HH:mm:ss} {message}{Environment.NewLine}");
    }
}
