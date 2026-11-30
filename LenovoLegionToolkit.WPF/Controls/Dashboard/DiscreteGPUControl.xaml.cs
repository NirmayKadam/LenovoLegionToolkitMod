using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls.Primitives;
using LenovoLegionToolkit.Lib;
using LenovoLegionToolkit.Lib.Controllers;
using LenovoLegionToolkit.Lib.Listeners;
using LenovoLegionToolkit.Lib.Utils;
using LenovoLegionToolkit.WPF.Extensions;
using LenovoLegionToolkit.WPF.Resources;
using LenovoLegionToolkit.WPF.Utils;
using LenovoLegionToolkit.WPF.Windows.Dashboard;

namespace LenovoLegionToolkit.WPF.Controls.Dashboard;

public partial class DiscreteGPUControl
{
    private readonly GPUController _gpuController = IoCContainer.Resolve<GPUController>();
    private readonly NativeWindowsMessageListener _nativeWindowsMessageListener = IoCContainer.Resolve<NativeWindowsMessageListener>();

    public DiscreteGPUControl()
    {
        InitializeComponent();

        this.WhileLoaded(() => _gpuController.Refreshed += GpuController_Refreshed, () => _gpuController.Refreshed -= GpuController_Refreshed);
        this.WhileLoaded(() => _nativeWindowsMessageListener.Changed += NativeWindowsMessageListener_Changed, () => _nativeWindowsMessageListener.Changed -= NativeWindowsMessageListener_Changed);

        IsVisibleChanged += DiscreteGPUControl_IsVisibleChanged;

        // Minimizing kept the hold (only a refresh checked for it): let go when the window is minimized or hidden, and
        // hold again (through a refresh) when it's back on screen (30 Nov).
        OnScreen.Track(this, SyncWithScreen);
    }

    private bool _wasOnScreen;

    private void SyncWithScreen()
    {
        var onScreen = OnScreen.Is(this);
        if (onScreen == _wasOnScreen)
            return;

        _wasOnScreen = onScreen;
        if (onScreen)
            _ = RefreshAsync();
        else
            _gpuController.Release(this);
    }

    protected override void OnFinishedLoading() { }

    protected override Task OnRefreshAsync()
    {
        if (!IsVisible || Window.GetWindow(this)?.WindowState == WindowState.Minimized)
            return Task.CompletedTask;

        if (!_gpuController.IsSupported())
            throw new InvalidOperationException("Unsupported operation");

        // The GPU check runs while this card is on screen (it lets go when hidden).
        _gpuController.Hold(this);
        return Task.CompletedTask;
    }

    private async void NativeWindowsMessageListener_Changed(object? sender, NativeWindowsMessageListener.ChangedEventArgs e)
    {
        if (e.Message != NativeWindowsMessage.DisplayDeviceChanged)
            return;

        if (Window.GetWindow(this)?.WindowState == WindowState.Minimized)
            return;

        Visibility = Visibility.Visible;
        await RefreshAsync();
    }

    private void DiscreteGPUControl_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
            return;

        _content.Visibility = Visibility.Hidden;

        // Game detection holds the check itself when it needs it, so this never stops it for anyone else.
        _gpuController.Release(this);
    }

    private void GpuController_Refreshed(object? sender, GPUStatus e) => Dispatcher.Post(() =>
    {
        if (!IsVisible)
            return;

        var tooltipStringBuilder = new StringBuilder(Resource.DiscreteGPUControl_PerformanceState);
        tooltipStringBuilder.AppendLine().Append(" · ").Append(e.PerformanceState ?? Resource.DiscreteGPUControl_PerformanceState_Unknown);

        if (e.State is GPUState.Unknown or GPUState.NvidiaGpuNotFound)
        {
            _discreteGPUStatusActiveIndicator.Visibility = Visibility.Collapsed;
            _discreteGPUStatusInactiveIndicator.Visibility = Visibility.Collapsed;
            _discreteGPUStatusDescription.Text = "-";
            _gpuInfoButton.ToolTip = null;
            _gpuInfoButton.IsEnabled = false;
            Visibility = Visibility.Collapsed;
            return;
        }

        if (e.State is GPUState.MonitorConnected)
            tooltipStringBuilder.AppendLine().AppendLine().Append(Resource.DiscreteGPUControl_MonitorConnected);

        if (e.State is GPUState.Active or GPUState.MonitorConnected)
        {
            var processesStringBuilder = new StringBuilder();

            if (e.ProcessCount > 0)
            {
                processesStringBuilder.Append(Resource.DiscreteGPUControl_Processes);
                foreach (var p in e.Processes.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
                    processesStringBuilder.AppendLine().Append(" · ").Append(p.Name);
            }
            else
            {
                processesStringBuilder.Append(Resource.DiscreteGPUControl_NoProcesses);
            }

            _discreteGPUStatusActiveIndicator.Visibility = Visibility.Visible;
            _discreteGPUStatusInactiveIndicator.Visibility = Visibility.Collapsed;
            _discreteGPUStatusPoweredOffIndicator.Visibility = Visibility.Collapsed;
            _discreteGPUStatusDescription.Text = _gpuController.CurrentPerformanceState is { } pState
                ? $"{Resource.Active} (P{(uint)pState})"
                : Resource.Active;
            _gpuInfoButton.ToolTip = tooltipStringBuilder.AppendLine().AppendLine().Append(processesStringBuilder).ToString();
            _gpuInfoButton.IsEnabled = true;
        }
        else if (e.State is GPUState.PoweredOff)
        {
            _discreteGPUStatusActiveIndicator.Visibility = Visibility.Collapsed;
            _discreteGPUStatusInactiveIndicator.Visibility = Visibility.Collapsed;
            _discreteGPUStatusPoweredOffIndicator.Visibility = Visibility.Visible;
            _discreteGPUStatusDescription.Text = Resource.PoweredOff;
            _gpuInfoButton.ToolTip = tooltipStringBuilder.ToString();
            _gpuInfoButton.IsEnabled = true;
        }
        else
        {
            _discreteGPUStatusActiveIndicator.Visibility = Visibility.Collapsed;
            _discreteGPUStatusInactiveIndicator.Visibility = Visibility.Visible;
            _discreteGPUStatusPoweredOffIndicator.Visibility = Visibility.Collapsed;
            _discreteGPUStatusDescription.Text = _gpuController.CurrentPerformanceState is { } pState
                ? $"{Resource.Inactive} (P{(uint)pState})"
                : Resource.Inactive;
            if (!string.IsNullOrEmpty(e.SleepBlockerReason))
            {
                tooltipStringBuilder.AppendLine().AppendLine().Append(e.SleepBlockerReason);
            }
            _gpuInfoButton.ToolTip = tooltipStringBuilder.ToString();
            _gpuInfoButton.IsEnabled = true;
        }

        _deactivateGPUButton.IsEnabled = e.State is GPUState.Active or GPUState.Inactive;
        _killAppsMenuItem.IsEnabled = e.State is GPUState.Active;
        _restartGPUMenuItem.IsEnabled = e.State is GPUState.Active or GPUState.Inactive;

        if (e.State is GPUState.Active or GPUState.Inactive)
        {
            _deactivateGPUButtonText.SetResourceReference(ForegroundProperty, "TextOnAccentFillColorPrimaryBrush");
            _deactivateGPUButtonIcon.SetResourceReference(ForegroundProperty, "TextOnAccentFillColorPrimaryBrush");
        }
        else
        {
            _deactivateGPUButtonText.SetResourceReference(ForegroundProperty, "TextFillColorDisabledBrush");
            _deactivateGPUButtonIcon.SetResourceReference(ForegroundProperty, "TextFillColorDisabledBrush");
        }

        _content.Visibility = Visibility.Visible;
    });

    private void DeactivateGPUButton_Click(object sender, RoutedEventArgs e)
    {
        if (_deactivateGPUButton.ContextMenu is null)
            return;

        _deactivateGPUButton.ContextMenu.PlacementTarget = _deactivateGPUButton;
        _deactivateGPUButton.ContextMenu.Placement = PlacementMode.Bottom;
        _deactivateGPUButton.ContextMenu.IsOpen = true;
    }

    private async void KillAppsMenuItem_Click(object sender, RoutedEventArgs e) =>
        await DeactivateAsync(_gpuController.KillGPUProcessesAsync, "Closing the apps using the GPU");

    private async void RestartGPUMenuItem_Click(object sender, RoutedEventArgs e) =>
        await DeactivateAsync(_gpuController.RestartGPUAsync, "Restarting the GPU");

    /// <summary>The button comes back with the next GPU check; after a failure it comes back at once.</summary>
    private async Task DeactivateAsync(Func<Task> action, string what)
    {
        _deactivateGPUButton.IsEnabled = false;
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"{what} failed.", ex);
            _deactivateGPUButton.IsEnabled = true;
        }
    }

    private void GpuInfoButton_Click(object sender, RoutedEventArgs e)
    {
        var window = new DiscreteGPUManagementWindow
        {
            Owner = Window.GetWindow(this)
        };
        window.ShowDialog();
    }
}
