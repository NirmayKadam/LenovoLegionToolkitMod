namespace LenovoLegionToolkit.WPF.Windows.Dashboard;

/// <summary>
/// The Custom mode view (<see cref="Controls.Views.CustomModeView"/>) in its own window, for the power mode card's
/// settings button, ITS mode and Power mode profiles. The Performance page shows the same view in the page.
/// </summary>
public partial class GodModeSettingsWindow
{
    public GodModeSettingsWindow()
    {
        InitializeComponent();
        _view.CloseRequested += (_, _) => Close();
    }
}
