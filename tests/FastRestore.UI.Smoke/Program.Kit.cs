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

    /// <summary>The VS theme keys the UI uses, with the colors of the light or dark theme.</summary>
    private static void Palette(ResourceDictionary resources, bool dark)
    {
        void Brush(object key, string light, string darkColor) => resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? darkColor : light));
        Brush(EnvironmentColors.ToolWindowBackgroundBrushKey, "#FFFFFF", "#1F1F1F");
        Brush(EnvironmentColors.ToolWindowTextBrushKey, "#1E1E1E", "#F1F1F1");
        Brush(EnvironmentColors.ToolWindowBorderBrushKey, "#CCCEDB", "#3F3F46");
        Brush(EnvironmentColors.EnvironmentBackgroundBrushKey, "#EAF2FB", "#2D2D30");
        Brush(EnvironmentColors.ComboBoxBackgroundBrushKey, "#FFFFFF", "#333337");
        Brush(EnvironmentColors.ComboBoxTextBrushKey, "#1E1E1E", "#F1F1F1");
        Brush(EnvironmentColors.ComboBoxBorderBrushKey, "#CCCEDB", "#434346");
        Brush(EnvironmentColors.SystemHighlightBrushKey, "#0078D7", "#264F78");
        Brush(EnvironmentColors.SystemHighlightTextBrushKey, "#FFFFFF", "#FFFFFF");
        Brush(CommonControlsColors.ButtonBrushKey, "#ECECF0", "#3F3F46");
        Brush(CommonControlsColors.ButtonTextBrushKey, "#1E1E1E", "#F1F1F1");
        Brush(CommonControlsColors.ButtonBorderBrushKey, "#CCCEDB", "#555555");
        Brush(CommonControlsColors.ButtonDefaultBrushKey, "#0078D4", "#0E639C");
        Brush(CommonControlsColors.ButtonDefaultTextBrushKey, "#FFFFFF", "#FFFFFF");
        Brush(CommonControlsColors.ButtonBorderDefaultBrushKey, "#0078D4", "#1C97EA");
        Brush(CommonControlsColors.ButtonHoverBrushKey, "#E0E3E6", "#505057");
        Brush(CommonControlsColors.ButtonHoverTextBrushKey, "#1E1E1E", "#F1F1F1");
        Brush(CommonControlsColors.ButtonBorderHoverBrushKey, "#0078D4", "#1C97EA");
        Brush(CommonControlsColors.ButtonPressedBrushKey, "#CCE4F7", "#264F78");
        Brush(CommonControlsColors.ButtonPressedTextBrushKey, "#1E1E1E", "#FFFFFF");
        Brush(CommonControlsColors.ButtonBorderPressedBrushKey, "#0078D4", "#1C97EA");
        Brush(CommonControlsColors.ButtonDisabledBrushKey, "#F3F3F3", "#2D2D30");
        Brush(CommonControlsColors.ButtonDisabledTextBrushKey, "#A2A4A5", "#6D6D6D");
        Brush(CommonControlsColors.ButtonBorderDisabledBrushKey, "#CCCEDB", "#3F3F46");
        Brush(VsBrushes.InfoBackgroundKey, "#FFF8DC", "#3A3A22");
        Brush(VsBrushes.InfoTextKey, "#1E1E1E", "#F1F1F1");
        Brush(VsBrushes.ActiveBorderKey, "#999999", "#666666");
    }
}
