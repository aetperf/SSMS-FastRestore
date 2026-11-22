using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace FastRestore.UI;

/// <summary>
/// <c>local:LogTail.Follow="True"</c> on a log TextBox: it shows the tail of the log and scrolls as lines arrive,
/// also when it opens (a log filled while collapsed). Scrolling up stops the following, so the lines read stay in view;
/// scrolling back to the bottom resumes it.
/// </summary>
public static class LogTail
{
    public static readonly DependencyProperty FollowProperty = DependencyProperty.RegisterAttached(
        "Follow", typeof(bool), typeof(LogTail), new PropertyMetadata(false, OnFollowChanged));

    /// <summary>Per TextBox: following the tail, and the offset to keep when not.</summary>
    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State", typeof(TailState), typeof(LogTail), new PropertyMetadata(null));

    public static bool GetFollow(DependencyObject element) => (bool)element.GetValue(FollowProperty);

    public static void SetFollow(DependencyObject element, bool value) => element.SetValue(FollowProperty, value);

    /// <summary>True while the TextBox follows the tail (for the tests).</summary>
    public static bool IsAtTail(TextBox box) => box.VerticalOffset + box.ViewportHeight >= box.ExtentHeight - 1;

    private static void OnFollowChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box || !(bool)e.NewValue || box.GetValue(StateProperty) is not null) return;

        var state = new TailState();
        box.SetValue(StateProperty, state);
        box.TextChanged += (_, _) => Later(box, () =>
        {
            if (state.Following) Bottom(box);
            else box.ScrollToVerticalOffset(state.Offset);
        });
        box.IsVisibleChanged += (_, args) =>
        {
            if (!(bool)args.NewValue) return;
            state.Following = true;
            Later(box, () => Bottom(box));
        };
        box.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, args) =>
        {
            // Only a move of the user: the text growing or the box resizing changes the extent or the viewport.
            if (state.Scrolling || args.ExtentHeightChange != 0 || args.ViewportHeightChange != 0) return;
            state.Offset = args.VerticalOffset;
            state.Following = args.VerticalOffset + args.ViewportHeight >= args.ExtentHeight - 1;
        }));
        Later(box, () => Bottom(box));
    }

    /// <summary>After the layout: the extent of the new text is known only then.</summary>
    private static void Later(TextBox box, Action action) =>
        box.Dispatcher.BeginInvoke(DispatcherPriority.Background, action);

    /// <summary>To the last line, without moving horizontally.</summary>
    private static void Bottom(TextBox box)
    {
        var state = (TailState)box.GetValue(StateProperty);
        state.Scrolling = true;
        try
        {
            box.ScrollToVerticalOffset(double.MaxValue);
            box.UpdateLayout();
        }
        finally
        {
            state.Scrolling = false;
        }

        state.Offset = box.VerticalOffset;
    }

    private sealed class TailState
    {
        public bool Following = true;
        public bool Scrolling;
        public double Offset;
    }
}
