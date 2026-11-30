namespace LenovoLegionToolkit.WPF.Windows.Dashboard;

/// <summary>
/// The discrete GPU view (<see cref="Controls.Views.DiscreteGPUView"/>) in its own window, for the discrete GPU card's
/// button. The Performance page shows the same view in the page.
/// </summary>
public partial class DiscreteGPUManagementWindow
{
    public DiscreteGPUManagementWindow()
    {
        InitializeComponent();
        _view.CloseRequested += (_, _) => Close();
    }
}
