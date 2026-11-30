using System.Windows;
using LenovoLegionToolkit.Lib.System;
using LenovoLegionToolkit.Lib.Utils;

namespace LenovoLegionToolkit.WPF.Utils;

/// <summary>
/// Saves power while nothing of Indra's is on screen: Windows' EcoQoS for the process while the main window is hidden
/// or minimized and the OSD isn't shown.
/// <para>
/// It used to also set the whole process to idle priority (from Lenovo Legion Toolkit). Idle priority runs only when the
/// CPU has nothing else to do, so under load (a game, Windows Update) the Fn+Q and Caps Lock pop-ups came many seconds
/// late, the OSD stalled in games, and the keyboard hook could answer too late, which makes Windows remove it without
/// telling. Task Manager's "Efficiency mode" pairs low priority with EcoQoS for background work that nobody waits for;
/// Indra in the tray still answers keys and shows things, so it keeps normal priority.
/// </para>
/// </summary>
internal static class EfficiencyMode
{
    private static bool? _applied;

    /// <summary>Power saving only while neither the main window nor the OSD is on screen.</summary>
    internal static bool ShouldSave(bool windowShown, bool osdShown) => !windowShown && !osdShown;

    /// <summary>Applies the mode for what is on screen now. UI thread; never throws.</summary>
    internal static void Update()
    {
        var window = App.MainWindowInstance;
        // The tray quick panel (Round F4) counts as the window being shown.
        var windowShown = (window is { IsVisible: true } && window.WindowState != WindowState.Minimized) || Windows.Utils.QuickPanelWindow.IsOpen;
        var osdShown = App.Current?.OsdWindow is { IsVisible: true };

        var save = ShouldSave(windowShown, osdShown);
        if (_applied == save)
            return;

        _applied = save;
        if (!ProcessEfficiency.Set(save))
            Log.Instance.Trace($"Windows refused the power-saving mode change. [on={save}]");
        else
            Log.Instance.Trace($"Power-saving mode {(save ? "on" : "off")}. [window={windowShown}, osd={osdShown}]");
    }
}
