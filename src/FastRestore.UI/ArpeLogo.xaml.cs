using System;
using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Input;

namespace FastRestore.UI;

/// <summary>The arpe.io logo at the top right of the windows; a click opens https://arpe.io.</summary>
public partial class ArpeLogo : UserControl
{
    public const string Url = "https://arpe.io";

    public ArpeLogo()
    {
        InitializeComponent();
        MouseLeftButtonUp += (_, _) => Open();
        KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space) Open();
        };
    }

    private static void Open()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Url) { UseShellExecute = true });
        }
        catch (Exception)
        {
            // No browser: nothing to do.
        }
    }
}
