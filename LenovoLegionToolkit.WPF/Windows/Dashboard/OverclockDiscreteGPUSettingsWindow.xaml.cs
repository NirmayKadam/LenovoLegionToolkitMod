namespace LenovoLegionToolkit.WPF.Windows.Dashboard;

/// <summary>
/// The GPU overclock view (<see cref="Controls.Views.GpuOverclockView"/>) in its own window, for the GPU overclock card's
/// settings button. The Performance page shows the same view in the page.
/// </summary>
public partial class OverclockDiscreteGPUSettingsWindow
{
    public OverclockDiscreteGPUSettingsWindow()
    {
        InitializeComponent();
        _view.CloseRequested += (_, _) => Close();
    }
}