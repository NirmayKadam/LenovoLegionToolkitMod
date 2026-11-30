using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LenovoLegionToolkit.WPF.Utils;

/// <summary>
/// Shows a Settings section or a former window's view inside a page that scrolls as a whole (Rounds F1 and F3).
/// </summary>
internal static class HostedSection
{
    /// <summary>Replaces the control's ScrollViewer with what it held. Does nothing when there is none.</summary>
    internal static T WithoutOwnScrolling<T>(T control) where T : UserControl
    {
        if (control.Content is ScrollViewer { Content: { } inner } scrollViewer)
        {
            scrollViewer.Content = null;
            control.Content = inner;
        }

        return control;
    }

    /// <summary>
    /// Lets the page scroll when the mouse wheel turns over a list or scroll area inside <paramref name="view"/> that can't
    /// scroll any further that way. A WPF scroll area takes every wheel turn, even with nothing to scroll, so the page
    /// stopped scrolling wherever such an area was under the mouse. Inside a window the view behaves as before.
    /// </summary>
    internal static T PassingWheelToPage<T>(T view) where T : FrameworkElement
    {
        view.PreviewMouseWheel += (_, e) =>
        {
            var inner = ScrollViewerUnder(e.OriginalSource as DependencyObject, view);
            if (inner is null || !ShouldPassToPage(e.Delta, inner.VerticalOffset, inner.ScrollableHeight))
                return;

            e.Handled = true;
            if (VisualTreeHelper.GetParent(view) is UIElement parent)
                parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = view });
        };
        return view;
    }

    /// <summary>
    /// Whether a wheel turn (<paramref name="delta"/> &gt; 0 is up) goes to the page: the area under the mouse has nothing
    /// to scroll, or is already at its top (turning up) or bottom (turning down).
    /// </summary>
    internal static bool ShouldPassToPage(int delta, double verticalOffset, double scrollableHeight) =>
        scrollableHeight <= 0 || (delta > 0 && verticalOffset <= 0) || (delta < 0 && verticalOffset >= scrollableHeight);

    /// <summary>The nearest scroll area around <paramref name="from"/>, inside <paramref name="root"/>; null when there's none.</summary>
    private static ScrollViewer? ScrollViewerUnder(DependencyObject? from, DependencyObject root)
    {
        for (var node = from; node is not null && !ReferenceEquals(node, root); node = node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if (node is ScrollViewer scrollViewer)
                return scrollViewer;
        }

        return null;
    }
}
