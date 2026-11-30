using LenovoLegionToolkit.Lib;

namespace LenovoLegionToolkit.WPF.Windows.Dashboard;

/// <summary>
/// The Fan curves view (<see cref="Controls.Views.FanCurvesView"/>) in its own window, for the places that open it as a
/// dialog (a power mode's tab in Power mode profiles). The Performance page shows the same view in the page.
/// </summary>
public partial class FanCurvesWindow
{
    public FanCurvesWindow()
    {
        InitializeComponent();
        _view.CloseRequested += (_, _) => Close();
    }

    /// <summary>Opened for one mode: that mode's curve is shown first.</summary>
    public FanCurvesWindow(PowerModeState initialMode) : this() => _view.InitialMode = initialMode;
}
