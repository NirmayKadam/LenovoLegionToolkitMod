using System;
using System.Windows;

namespace LenovoLegionToolkit.WPF.Utils;

/// <summary>
/// Whether a control can be seen: loaded, visible, and its own window shown and not minimized. WPF's
/// <see cref="UIElement.IsVisible"/> stays true while the window is minimized, and a control in a hidden window
/// stays loaded, so work tied to either kept running unseen (30 Nov: the dGPU check in the tray, dashboard sensors
/// while minimized). Works for any window the control is in, not only the main one.
/// </summary>
public static class OnScreen
{
    public static bool Is(FrameworkElement element) =>
        element.IsLoaded && element.IsVisible && Window.GetWindow(element) is { } window && IsShown(window.IsVisible, window.WindowState);

    /// <summary>The window part of the rule: shown and not minimized.</summary>
    public static bool IsShown(bool windowVisible, WindowState state) => windowVisible && state != WindowState.Minimized;

    /// <summary>
    /// Calls <paramref name="changed"/> (on the UI thread) whenever <see cref="Is"/> may have changed: the control
    /// shown or hidden, loaded or unloaded, its window shown, hidden, minimized or restored.
    /// </summary>
    public static void Track(FrameworkElement element, Action changed)
    {
        Window? window = null;
        void OnWindowChanged(object? sender, EventArgs e) => changed();
        void OnWindowVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => changed();

        element.IsVisibleChanged += (_, _) => changed();
        element.Loaded += (_, _) =>
        {
            window = Window.GetWindow(element);
            if (window is not null)
            {
                window.StateChanged += OnWindowChanged;
                window.IsVisibleChanged += OnWindowVisibleChanged;
            }

            changed();
        };
        element.Unloaded += (_, _) =>
        {
            if (window is not null)
            {
                window.StateChanged -= OnWindowChanged;
                window.IsVisibleChanged -= OnWindowVisibleChanged;
                window = null;
            }

            changed();
        };
    }
}
