namespace LenovoLegionToolkit.WPF.Windows.Dashboard;

/// <summary>
/// The Power mode profiles view (<see cref="Controls.Views.PowerModeProfilesView"/>) in its own window, for the places
/// that open it as a dialog (the power mode details card, the Windows power mode and plan windows). The Performance page
/// shows the same view in the page.
/// </summary>
public partial class PowerModeProfilesWindow
{
    public PowerModeProfilesWindow()
    {
        InitializeComponent();
        _view.CloseRequested += (_, _) => Close();
    }
}
