using System;
using System.Threading.Tasks;
using System.Windows;
using LenovoLegionToolkit.Lib;
using LenovoLegionToolkit.Lib.Controllers;
using LenovoLegionToolkit.Lib.Utils;
using LenovoLegionToolkit.WPF.Resources;
using LenovoLegionToolkit.WPF.Utils;

namespace LenovoLegionToolkit.WPF.Controls.Views;

/// <summary>
/// GPU overclock and undervolt offsets (Round F3: the window's content, shown in the Performance page and in the GPU
/// overclock window). Everything is read again each time it's shown, so turning the overclock on or off on the card is
/// reflected (the window read it once, when it opened).
/// </summary>
public partial class GpuOverclockView
{
    private readonly GPUOverclockController _gpuOverclockController = IoCContainer.Resolve<GPUOverclockController>();

    /// <summary>"Apply and close" or "Save" was used (the window that hosts this view closes then).</summary>
    public event EventHandler? CloseRequested;

    private bool _inPage;

    /// <summary>Shows "Apply and close"; off when the view is part of a page (Apply and Save stay).</summary>
    public bool ShowCloseButton
    {
        get => !_inPage;
        set
        {
            _inPage = !value;
            _applyAndCloseButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public GpuOverclockView()
    {
        InitializeComponent();
        Loaded += async (_, _) => await UiErrors.RunAsync("Reading the GPU's overclock ranges", ShowStateAsync);
    }

    private async Task ShowStateAsync()
    {
        _afterburnerNote.Visibility = AfterburnerDetector.IsRunning() ? Visibility.Visible : Visibility.Collapsed;

        var (enabled, info) = _gpuOverclockController.GetState();
        _applyCloseGrid.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        _saveGrid.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        _contentGrid.IsEnabled = false;

        await PopulateAsync(info);
    }

    private async Task PopulateAsync(GPUOverclockInfo info)
    {
        var ((minCoreDeltaMhz, maxCoreDeltaMhz), (minMemoryDeltaMhz, maxMemoryDeltaMhz), (minVoltageMv, maxVoltageMv)) =
            await Task.Run(_gpuOverclockController.GetRanges);

        _coreSlider.Minimum = minCoreDeltaMhz;
        _coreSlider.Maximum = maxCoreDeltaMhz;
        _coreSlider.Value = Math.Clamp(info.CoreDeltaMhz, minCoreDeltaMhz, maxCoreDeltaMhz);

        _memorySlider.Minimum = minMemoryDeltaMhz;
        _memorySlider.Maximum = maxMemoryDeltaMhz;
        _memorySlider.Value = Math.Clamp(info.MemoryDeltaMhz, minMemoryDeltaMhz, maxMemoryDeltaMhz);

        _voltageCapSlider.Minimum = minVoltageMv - _voltageCapSlider.TickFrequency;
        _voltageCapSlider.Maximum = maxVoltageMv;
        _voltageCapSlider.Value = info.VoltageCapMv >= minVoltageMv
            ? Math.Min(info.VoltageCapMv, maxVoltageMv)
            : _voltageCapSlider.Minimum;

        _voltageLockSlider.Minimum = minVoltageMv - _voltageLockSlider.TickFrequency;
        _voltageLockSlider.Maximum = maxVoltageMv;
        _voltageLockSlider.Value = info.VoltageLockMv >= minVoltageMv
            ? Math.Min(info.VoltageLockMv, maxVoltageMv)
            : _voltageLockSlider.Minimum;

        _coreLabel.Content = $"{(int)_coreSlider.Value:+0;-0;0} {Resource.MHz}";
        _memoryLabel.Content = $"{(int)_memorySlider.Value:+0;-0;0} {Resource.MHz}";
        _voltageCapLabel.Content = _voltageCapSlider.Value <= _voltageCapSlider.Minimum ? Resource.Off : $"{(int)_voltageCapSlider.Value} {Resource.mV}";
        _voltageLockLabel.Content = _voltageLockSlider.Value <= _voltageLockSlider.Minimum ? Resource.Off : $"{(int)_voltageLockSlider.Value} {Resource.mV}";

        _contentGrid.IsEnabled = true;
    }

    private void CoreSlider_OnValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_coreLabel != null && _coreSlider != null)
            _coreLabel.Content = $"{(int)_coreSlider.Value:+0;-0;0} {Resource.MHz}";
    }

    private void MemorySlider_OnValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_memoryLabel != null && _memorySlider != null)
            _memoryLabel.Content = $"{(int)_memorySlider.Value:+0;-0;0} {Resource.MHz}";
    }

    private void VoltageCapSlider_OnValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_voltageCapLabel == null || _voltageCapSlider == null) return;

        if (_voltageCapSlider.Value <= _voltageCapSlider.Minimum)
        {
            _voltageCapLabel.Content = Resource.Off;
        }
        else
        {
            _voltageCapLabel.Content = $"{(int)_voltageCapSlider.Value} {Resource.mV}";
            if (_voltageLockSlider != null && _voltageLockSlider.Value > _voltageLockSlider.Minimum)
                _voltageLockSlider.Value = _voltageLockSlider.Minimum;
        }
    }

    private void VoltageLockSlider_OnValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_voltageLockLabel == null || _voltageLockSlider == null) return;

        if (_voltageLockSlider.Value <= _voltageLockSlider.Minimum)
        {
            _voltageLockLabel.Content = Resource.Off;
        }
        else
        {
            _voltageLockLabel.Content = $"{(int)_voltageLockSlider.Value} {Resource.mV}";
            if (_voltageCapSlider != null && _voltageCapSlider.Value > _voltageCapSlider.Minimum)
                _voltageCapSlider.Value = _voltageCapSlider.Minimum;
        }
    }

    private async void ApplyButton_Click(object sender, RoutedEventArgs e)
    {
        Save();
        await UiErrors.RunAsync("Applying the GPU overclock", async () => ShowResult(await ApplyAsync()));
    }

    private async void ApplyAndCloseButton_Click(object sender, RoutedEventArgs e)
    {
        Save();
        try
        {
            ShowResult(await ApplyAsync());
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            // The values are saved; sending them to the driver failed. The window stays open to show it.
            UiErrors.Report("Applying the GPU overclock", ex);
        }
    }

    /// <summary>Says what actually happened, instead of always "applied".</summary>
    private static void ShowResult(GPUOverclockApplyResult result)
    {
        var (message, type) = result switch
        {
            GPUOverclockApplyResult.Applied => (Resource.Snackbar_SettingsApplied_Message, SnackbarType.Success),
            GPUOverclockApplyResult.AppliedWithoutVoltageLock => (Resource.OverclockDiscreteGPUSettingsWindow_VoltageLockSkipped, SnackbarType.Warning),
            GPUOverclockApplyResult.Failed => (Resource.OverclockDiscreteGPUSettingsWindow_ApplyFailed, SnackbarType.Error),
            GPUOverclockApplyResult.DisabledAfterInterruptedApply => (Resource.OverclockDiscreteGPUControl_DisabledAfterCrash, SnackbarType.Warning),
            GPUOverclockApplyResult.SkippedForAfterburner => (Resource.GpuOverclock_SkippedForAfterburner, SnackbarType.Info),
            _ => (Resource.OverclockDiscreteGPUSettingsWindow_NotApplied, SnackbarType.Info),
        };

        SnackbarHelper.Show(Resource.OverclockDiscreteGPUSettingsWindow_Title, message, type);
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        Save();
        SnackbarHelper.Show(Resource.OverclockDiscreteGPUSettingsWindow_Title, Resource.Snackbar_SettingsApplied_Message, SnackbarType.Success);
        if (!_inPage)
            CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Save()
    {
        var (enabled, _) = _gpuOverclockController.GetState();
        int voltageLock = _voltageLockSlider.Value <= _voltageLockSlider.Minimum ? 0 : (int)_voltageLockSlider.Value;
        int voltageCap = _voltageCapSlider.Value <= _voltageCapSlider.Minimum ? 0 : (int)_voltageCapSlider.Value;
        var info = new GPUOverclockInfo((int)_coreSlider.Value, (int)_memorySlider.Value, voltageLock, voltageCap);

        _gpuOverclockController.SaveState(enabled, info);
    }

    private Task<GPUOverclockApplyResult> ApplyAsync() => _gpuOverclockController.ApplyStateAsync();
}
