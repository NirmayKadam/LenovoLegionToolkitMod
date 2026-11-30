using System;
using System.Windows.Input;

namespace LenovoLegionToolkit.WPF.Windows.Osd;

/// <summary>
/// The on-screen display settings view (<see cref="Controls.Views.OsdSettingsView"/>) in its own window, for App
/// behaviour's OSD card. The Games page shows the same view in the page.
/// </summary>
public partial class OsdSettingsWindow
{
    public OsdSettingsWindow()
    {
        InitializeComponent();
        _view.CloseRequested += (_, _) => Close();
    }

    /// <summary>Dragging the window by its title.</summary>
    private void TitleArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed)
            return;

        try
        {
            DragMove();
            e.Handled = true;
        }
        catch (InvalidOperationException)
        {
            // The button was already released (DragMove needs it held down).
        }
    }
}