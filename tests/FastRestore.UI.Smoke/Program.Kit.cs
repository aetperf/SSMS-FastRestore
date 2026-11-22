using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FastRestore.Core;
using FastRestore.Core.Restore;
using FastRestore.Core.Sql;
using FastRestore.UI;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Task = System.Threading.Tasks.Task; // the SDK 15 (SSMS 20 build) also has Microsoft.VisualStudio.Shell.Task

namespace FastRestore.UI.Smoke;

/// <summary>What both harnesses share: checks, waits, screenshots, the VS palette.</summary>
internal static partial class Program
{
    private static readonly List<string> Failures = new();
    private static string _output = ".";
    private static string _theme = "light";

    private static T Find<T>(DependencyObject root, Func<T, bool> match) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T found && match(found)) return found;
            try
            {
                return Find(child, match);
            }
            catch (InvalidOperationException)
            {
            }
        }

        throw new InvalidOperationException($"No {typeof(T).Name} found.");
    }

    private static void Show(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = 40;
        window.Top = 40;
        window.ShowActivated = false;
        window.Show();
    }

    private static void Check(bool condition, string what)
    {
        if (!condition) Failures.Add("Check failed: " + what);
    }

    private static async Task Until(Func<bool> condition, string what, int seconds = 10)
    {
        DateTime end = DateTime.Now.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.Now > end) throw new TimeoutException("Timed out waiting until " + what + ". " + string.Join(" | ", Failures));
            await Task.Delay(50);
        }
    }

    private static async Task Snapshot(Window window, string name)
    {
        window.UpdateLayout();
        await Task.Delay(300);
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var content = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)content.ActualWidth + 28, (int)content.ActualHeight + 28, 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (DrawingContext dc = background.RenderOpen()) dc.DrawRectangle(window.Background, null, new Rect(0, 0, bitmap.Width, bitmap.Height));
        bitmap.Render(background);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream file = File.Create(Path.Combine(_output, $"{name}-{_theme}.png"));
        encoder.Save(file);
    }

    /// <summary>
    /// The VS theme keys the UI uses, with the colors of the light, dark or blue theme. The light column is SSMS 22 Light,
    /// sampled on a screenshot of FastRestore in it (2026-11-22: window #F7FAFC, selection #006CBE, buttons #ECECF0). The blue column is the SSMS 20
    /// default theme (VS 2017 Blue, read from its ShellColors.pkgdef): a navy EnvironmentBackground around white tool
    /// windows, a grey default button with a blue border. System colors (highlight, info) keep the light values.
    /// </summary>
    private static void Palette(ResourceDictionary resources, string theme)
    {
        void Brush(object key, string light, string dark, string? blue = null) =>
            resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(theme switch { "dark" => dark, "blue" => blue ?? light, _ => light }));
        Brush(EnvironmentColors.ToolWindowBackgroundBrushKey, "#F7FAFC", "#1F1F1F", "#FFFFFF");
        Brush(EnvironmentColors.ToolWindowTextBrushKey, "#1E1E1E", "#F1F1F1", "#000000");
        Brush(EnvironmentColors.ToolWindowBorderBrushKey, "#CCCEDB", "#3F3F46", "#8E9BBC");
        Brush(EnvironmentColors.EnvironmentBackgroundBrushKey, "#F7FAFC", "#2D2D30", "#293955");
        Brush(EnvironmentColors.CommandBarGradientBeginBrushKey, "#F7FAFC", "#2D2D30", "#CFD6E5");
        Brush(EnvironmentColors.ComboBoxBackgroundBrushKey, "#FFFFFF", "#333337", "#FCFCFC");
        Brush(EnvironmentColors.ComboBoxTextBrushKey, "#1E1E1E", "#F1F1F1", "#000000");
        Brush(EnvironmentColors.ComboBoxBorderBrushKey, "#CCCEDB", "#434346", "#BDC5D8");
        Brush(EnvironmentColors.SystemHighlightBrushKey, "#006CBE", "#0078D7", "#0078D7"); // the accent; #006CBE in SSMS 22 light
        Brush(EnvironmentColors.SystemHighlightTextBrushKey, "#FFFFFF", "#FFFFFF");
        Brush(CommonControlsColors.ButtonBrushKey, "#ECECF0", "#3F3F46", "#ECECF0");
        Brush(CommonControlsColors.ButtonTextBrushKey, "#1E1E1E", "#F1F1F1", "#1E1E1E");
        Brush(CommonControlsColors.ButtonBorderBrushKey, "#CCCEDB", "#555555", "#ACACAC");
        Brush(CommonControlsColors.ButtonDefaultBrushKey, "#ECECF0", "#3F3F46", "#ECECF0"); // grey, as in the real themes: not the accent
        Brush(CommonControlsColors.ButtonDefaultTextBrushKey, "#1E1E1E", "#F1F1F1", "#1E1E1E");
        Brush(CommonControlsColors.ButtonBorderDefaultBrushKey, "#0078D4", "#1C97EA", "#3399FF");
        Brush(CommonControlsColors.ButtonHoverBrushKey, "#E0E3E6", "#505057", "#C9DEF5");
        Brush(CommonControlsColors.ButtonHoverTextBrushKey, "#1E1E1E", "#F1F1F1", "#1E1E1E");
        Brush(CommonControlsColors.ButtonBorderHoverBrushKey, "#0078D4", "#1C97EA", "#3399FF");
        Brush(CommonControlsColors.ButtonPressedBrushKey, "#CCE4F7", "#264F78", "#007ACC");
        Brush(CommonControlsColors.ButtonPressedTextBrushKey, "#1E1E1E", "#FFFFFF", "#FFFFFF");
        Brush(CommonControlsColors.ButtonBorderPressedBrushKey, "#0078D4", "#1C97EA", "#007ACC");
        Brush(CommonControlsColors.ButtonDisabledBrushKey, "#F3F3F3", "#2D2D30", "#F5F5F5");
        Brush(CommonControlsColors.ButtonDisabledTextBrushKey, "#A2A4A5", "#6D6D6D", "#A2A4A5");
        Brush(CommonControlsColors.ButtonBorderDisabledBrushKey, "#CCCEDB", "#3F3F46", "#CCCEDB");
        Brush(VsBrushes.InfoBackgroundKey, "#FFF8DC", "#3A3A22");
        Brush(VsBrushes.InfoTextKey, "#1E1E1E", "#F1F1F1");
        Brush(VsBrushes.ActiveBorderKey, "#999999", "#666666");
    }
}
