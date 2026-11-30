using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Documents;
using FastRestore.Core;

namespace FastRestore.UI;

/// <summary>
/// About SSMS FastRestore: the versions (extension, VSIX, SSMS, .NET, Windows), the FastTransfer found (path, version,
/// signature, license, backup driver), the licenses, and Copy diagnostics.
/// </summary>
public partial class AboutWindow : Window
{
    private readonly AboutInfo _info;

    public AboutWindow(AboutInfo info)
    {
        _info = info;
        InitializeComponent();
        Subtitle.Text = $"Version {info.ExtensionVersion} · restore tables from SQL Server backups with FastTransfer";
        Lines.ItemsSource = info.Lines();
        Commercial.Text = AboutInfo.CommercialNotice;
        LicenseLink.Tag = AboutInfo.LicenseUrl;
        LicenseLink.ToolTip = AboutInfo.LicenseUrl;
        RepositoryLink.Tag = AboutInfo.RepositoryUrl;
        RepositoryLink.ToolTip = AboutInfo.RepositoryUrl;
        FastTransferLink.Tag = AboutInfo.FastTransferUrl;
        FastTransferLinkText.Text = AboutInfo.FastTransferUrl;
    }

    public static void Open(Window owner, AboutInfo info) =>
        new AboutWindow(info) { Owner = owner, Language = owner.Language }.ShowDialog();

    /// <summary>The text copied by Copy diagnostics, for the checks.</summary>
    public string Diagnostics => _info.Diagnostics();

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(Diagnostics);
            Copied.Text = "Copied: no server nor database name, your folders replaced.";
        }
        catch (Exception)
        {
            // The clipboard can be held by another program.
            Copied.Text = "The clipboard is busy: try again.";
        }
    }

    private void OnLink(object sender, RoutedEventArgs e)
    {
        if (sender is not Hyperlink { Tag: string url }) return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception)
        {
            // No browser: the address is in the tooltip.
        }
    }
}
