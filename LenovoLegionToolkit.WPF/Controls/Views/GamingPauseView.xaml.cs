using System;
using System.Threading.Tasks;
using System.Windows;
using LenovoLegionToolkit.Lib;
using LenovoLegionToolkit.Lib.GameProfiles;
using LenovoLegionToolkit.Lib.Settings;
using LenovoLegionToolkit.Lib.Utils;

namespace LenovoLegionToolkit.WPF.Controls.Views;

/// <summary>
/// The "While a game runs" card on the Games page (30 Nov): which of Indra's optional parts pause while a game runs.
/// A change applies at once (game detection runs only while something could be paused).
/// </summary>
public partial class GamingPauseView
{
    private readonly ApplicationSettings _settings = IoCContainer.Resolve<ApplicationSettings>();
    private readonly GamingPauseController _controller = IoCContainer.Resolve<GamingPauseController>();

    public GamingPauseView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _hwinfo.IsChecked = _settings.Store.PauseHWiNFOWhileGaming;
            _history.IsChecked = _settings.Store.PauseSensorHistoryWhileGaming;
        };
    }

    private async void CheckBox_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _settings.Store.PauseHWiNFOWhileGaming = _hwinfo.IsChecked == true;
            _settings.Store.PauseSensorHistoryWhileGaming = _history.IsChecked == true;
            _settings.SynchronizeStore();
            await Task.Run(_controller.ApplyAsync);
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Gaming pause: saving the choice failed.", ex);
        }
    }
}
