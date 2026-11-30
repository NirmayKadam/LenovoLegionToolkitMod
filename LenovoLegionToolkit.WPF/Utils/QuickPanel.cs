using System;
using System.Windows;

namespace LenovoLegionToolkit.WPF.Utils;

/// <summary>What a click on the tray icon does (Round F4).</summary>
public enum TrayClickAction
{
    ToggleQuickPanel,
    OpenIndra
}

/// <summary>The tray quick panel's rules, kept apart from its window so they can be checked.</summary>
public static class QuickPanel
{
    /// <summary>A double click always opens Indra; a single click opens the quick panel unless the user turned that off.</summary>
    public static TrayClickAction OnClick(bool quickPanelSetting, bool doubleClick) =>
        doubleClick || !quickPanelSetting ? TrayClickAction.OpenIndra : TrayClickAction.ToggleQuickPanel;

    /// <summary>
    /// Where the panel goes: in the corner of the work area next to the taskbar (bottom right for a taskbar at the bottom
    /// or on the right, top right for one at the top, bottom left for one on the left), <paramref name="margin"/> from
    /// the edges, and never outside the work area.
    /// </summary>
    public static Point Place(Rect workArea, Rect screen, Size panel, double margin = 12)
    {
        var taskbarOnTop = workArea.Top > screen.Top;
        var taskbarOnLeft = workArea.Left > screen.Left;

        var x = taskbarOnLeft ? workArea.Left + margin : workArea.Right - panel.Width - margin;
        var y = taskbarOnTop ? workArea.Top + margin : workArea.Bottom - panel.Height - margin;

        x = Math.Max(workArea.Left, Math.Min(x, workArea.Right - panel.Width));
        y = Math.Max(workArea.Top, Math.Min(y, workArea.Bottom - panel.Height));
        return new Point(x, y);
    }

    /// <summary>
    /// Shows every card header under <paramref name="root"/> with its title only (the description moves to a tooltip):
    /// the Dashboard's full descriptions squeezed the panel's cards into a narrow column of text.
    /// </summary>
    public static int MakeHeadersCompact(DependencyObject root)
    {
        var count = 0;
        var pending = new System.Collections.Generic.Stack<DependencyObject>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (node is Controls.CardHeaderControl header)
            {
                header.Compact = true;
                count++;
            }

            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); i++)
                pending.Push(System.Windows.Media.VisualTreeHelper.GetChild(node, i));
        }

        return count;
    }

    /// <summary>"CPU 62 °C · GPU 55 °C", "GPU asleep" when the discrete GPU reads nothing, "–" for a CPU that reads nothing.</summary>
    public static string Temperatures(int cpu, int gpu, Func<int, string> format, string gpuAsleep) =>
        $"CPU {(cpu > 0 ? format(cpu) : "–")} · {(gpu > 0 ? "GPU " + format(gpu) : gpuAsleep)}";
}
