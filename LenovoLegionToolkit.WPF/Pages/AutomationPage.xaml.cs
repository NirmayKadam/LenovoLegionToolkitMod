using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using LenovoLegionToolkit.Lib;
using LenovoLegionToolkit.Lib.Automation;
using LenovoLegionToolkit.Lib.Automation.Pipeline;
using LenovoLegionToolkit.Lib.Automation.Pipeline.Triggers;
using LenovoLegionToolkit.Lib.Automation.Steps;
using LenovoLegionToolkit.Lib.Extensions;
using LenovoLegionToolkit.Lib.Features;
using LenovoLegionToolkit.Lib.Settings;
using LenovoLegionToolkit.Lib.Utils;
using LenovoLegionToolkit.WPF.Controls.Automation;
using LenovoLegionToolkit.Lib.Station.Services;
using LenovoLegionToolkit.WPF.Extensions;
using LenovoLegionToolkit.WPF.Resources;
using LenovoLegionToolkit.WPF.Utils;
using LenovoLegionToolkit.WPF.Windows.Automation;
using LenovoLegionToolkit.WPF.Windows.Utils;
using Wpf.Ui.Common;
using MenuItem = Wpf.Ui.Controls.MenuItem;

namespace LenovoLegionToolkit.WPF.Pages;

public partial class AutomationPage
{
    private readonly AutomationProcessor _automationProcessor = IoCContainer.Resolve<AutomationProcessor>();
    private readonly ApplicationSettings _settings = IoCContainer.Resolve<ApplicationSettings>();

    private IAutomationStep[] _supportedAutomationSteps = [];
    private int _totalAutomationStepsCount = 0;

    public AutomationPage()
    {
        Initialized += AutomationPage_Initialized;

        InitializeComponent();
    }

    private async void AutomationPage_Initialized(object? sender, EventArgs e)
    {
        await RefreshAsync();
    }


    private async void EnableAutomaticPipelinesToggle_Click(object sender, RoutedEventArgs e)
    {
        var isChecked = _enableAutomaticPipelinesToggle.IsChecked;
        if (isChecked.HasValue)
        {
            await UiErrors.RunAsync("Turning automations on or off", () => _automationProcessor.SetEnabledAsync(isChecked.Value));
        }
    }

    private void NewAutomaticPipelineButton_Click(object sender, RoutedEventArgs e)
    {
        var existingTriggersTypes = _automaticPipelinesStackPanel.Children.ToArray()
            .OfType<AutomationPipelineControl>()
            .Select(c => c.AutomationPipeline.Trigger)
            .Where(t => t is not null)
            .Select(t => t!.GetType())
            .ToHashSet();

        var window = new CreateAutomationPipelineWindow(existingTriggersTypes, AddAutomaticPipeline) { Owner = Window.GetWindow(this) };
        window.ShowDialog();
    }

    private async void NewManualPipelineButton_Click(object sender, RoutedEventArgs e)
    {
        await AddManualPipelineAsync();
    }

    /// <summary>Round F8: the ready-made automations, as a menu under the button.</summary>
    private void RecipesButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = _recipesButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var recipe in Enum.GetValues<AutomationRecipe>())
        {
            var item = new MenuItem { Header = AutomationRecipeText.Name(recipe), ToolTip = AutomationRecipeText.Description(recipe) };
            item.Click += async (_, _) => await AddRecipeAsync(recipe);
            menu.Items.Add(item);
        }

        menu.IsOpen = true;
    }

    /// <summary>
    /// Adds a recipe's automations at the top of the list, not saved: Save and Revert appear, so the user checks them first.
    /// Not added when one of its triggers already has an automation (only one is allowed per such trigger).
    /// </summary>
    private async Task AddRecipeAsync(AutomationRecipe recipe)
    {
        try
        {
            var (low, high) = await GetRefreshRatesAsync();
            var pipelines = AutomationRecipes.Build(recipe, AutomationRecipeText.Name(recipe), low, high,
                step => _supportedAutomationSteps.Any(s => s.GetType() == step.GetType()),
                TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow));

            if (pipelines.Count == 0)
            {
                await SnackbarHelper.ShowAsync(AutomationRecipeText.Name(recipe), Resource.AutomationRecipes_NotSupported, SnackbarType.Warning);
                return;
            }

            var conflicts = AutomationRecipes.Conflicts(CurrentPipelines(), pipelines);
            if (conflicts.Count > 0)
            {
                await MessageBoxHelper.ShowAsync(this, AutomationRecipeText.Name(recipe),
                    string.Format(Resource.AutomationRecipes_Conflict, string.Join(", ", conflicts.Select(t => t.DisplayName))));
                return;
            }

            foreach (var pipeline in pipelines.Reverse())
                _automaticPipelinesStackPanel.Children.Insert(0, GenerateControl(pipeline, _automaticPipelinesStackPanel));

            _noAutomaticActionsText.Visibility = Visibility.Collapsed;
            _scrollViewer.ScrollToTop();
            PipelinesChanged();
            await SnackbarHelper.ShowAsync(AutomationRecipeText.Name(recipe), Resource.AutomationRecipes_Added, SnackbarType.Info);
        }
        catch (Exception ex)
        {
            UiErrors.Report("Adding a ready-made automation", ex);
        }
    }

    private static async Task<(RefreshRate? Low, RefreshRate? High)> GetRefreshRatesAsync()
    {
        try
        {
            var feature = IoCContainer.Resolve<RefreshRateFeature>();
            if (!await feature.IsSupportedAsync())
                return (null, null);

            var rates = await feature.GetAllStatesAsync();
            return (AutomationRecipes.PickLow(rates), AutomationRecipes.PickHigh(rates));
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Ready-made automations: the refresh rates couldn't be read; no refresh rate step is added.", ex);
            return (null, null);
        }
    }

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _saveButton.IsEnabled = false;
            _saveButton.Content = Resource.Saving;

            var automaticPipelines = _automaticPipelinesStackPanel.Children.ToArray()
                .OfType<AutomationPipelineControl>()
                .Select(c => c.CreateAutomationPipeline())
                .ToList();

            var manualPipelines = _manualPipelinesStackPanel.Children.ToArray()
                .OfType<AutomationPipelineControl>()
                .Select(c => c.CreateAutomationPipeline())
                .ToList();

            var pipelines = new List<AutomationPipeline>();
            pipelines.AddRange(automaticPipelines);
            pipelines.AddRange(manualPipelines);

            await _automationProcessor.ReloadPipelinesAsync(pipelines);
            await RefreshAsync();

            await SnackbarHelper.ShowAsync(Resource.AutomationPage_Saved_Title, Resource.AutomationPage_Saved_Message);
        }
        catch (Exception ex)
        {
            UiErrors.Report("Saving the automations", ex);
        }
        finally
        {
            _saveButton.Content = Resource.Save;
            _saveButton.IsEnabled = true;
        }
    }

    private async void RevertButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshAsync();

        await SnackbarHelper.ShowAsync(Resource.AutomationPage_Reverted_Title, Resource.AutomationPage_Reverted_Message);
    }


    private async Task RefreshAsync()
    {
        _scrollViewer.ScrollToTop();

        _loaderAutomatic.IsLoading = true;
        _loaderManual.IsLoading = true;

        var initializedTasks = new List<Task> { Task.Delay(TimeSpan.FromSeconds(1)) };

        _enableAutomaticPipelinesToggle.IsChecked = _automationProcessor.IsEnabled;



        _automaticPipelinesStackPanel.Children.Clear();
        _manualPipelinesStackPanel.Children.Clear();

        var pipelines = await _automationProcessor.GetPipelinesAsync();

        if (_supportedAutomationSteps.IsEmpty())
            _supportedAutomationSteps = await GetSupportedAutomationStepsAsync();

        foreach (var pipeline in pipelines.Where(p => p.Trigger is not null))
        {
            var control = GenerateControl(pipeline, _automaticPipelinesStackPanel);
            _automaticPipelinesStackPanel.Children.Add(control);
            initializedTasks.Add(control.InitializedTask);
        }

        foreach (var pipeline in pipelines.Where(p => p.Trigger is null))
        {
            var control = GenerateControl(pipeline, _manualPipelinesStackPanel, false);
            _manualPipelinesStackPanel.Children.Add(control);
            initializedTasks.Add(control.InitializedTask);
        }

        _saveRevertStackPanel.Visibility = Visibility.Collapsed;

        _noAutomaticActionsText.Visibility = _automaticPipelinesStackPanel.Children.Count < 1
            ? Visibility.Visible
            : Visibility.Collapsed;
        _noManualActionsText.Visibility = _manualPipelinesStackPanel.Children.Count < 1
            ? Visibility.Visible
            : Visibility.Collapsed;

        await Task.WhenAll(initializedTasks);

        // Each automation checked itself while the others were still loading; check again with all of them.
        foreach (var control in PipelineControls())
            control.RefreshValidationWarnings();

        _loaderAutomatic.IsLoading = false;
        _loaderManual.IsLoading = false;
    }

    private async Task<IAutomationStep[]> GetSupportedAutomationStepsAsync()
    {
        var steps = new List<IAutomationStep>
        {
            new AIEngineAutomationStep(default),
            new AlwaysOnUsbAutomationStep(default),
            new BatteryAutomationStep(default),
            new BatteryNightChargeAutomationStep(default),
            new DeactivateGPUAutomationStep(default),
            new DelayAutomationStep(default),
            new DisplayBrightnessAutomationStep(50),
            new DpiScaleAutomationStep(default),
            new FlipToStartAutomationStep(default),
            new FnLockAutomationStep(default),
            new CycleGodModePresetAutomationStep(),
            new GodModePresetAutomationStep(default),
            new HardwareSensorsAutomationStep(default),
            new HDRAutomationStep(default),
            new AutoColorManagementAutomationStep(default),
            new ITSModeAutomationStep(default),
            new HybridModeAutomationStep(default),
            new InstantBootAutomationStep(default),
            new MacroAutomationStep(default),
            new MicrophoneAutomationStep(default),
            new SpeakerAutomationStep(default),
            new SpeakerVolumeAutomationStep(default),
            new NotificationAutomationStep(default),
            new OneLevelWhiteKeyboardBacklightAutomationStep(default),
            new OverclockDiscreteGPUAutomationStep(default),
            new OverDriveAutomationStep(default),
            new PanelLogoBacklightAutomationStep(default),
            new PlaySoundAutomationStep(default),
            new PortsBacklightAutomationStep(default),
            new PowerModeAutomationStep(default),
            new QuickActionAutomationStep(default),
            new RefreshRateAutomationStep(default),
            new ResolutionAutomationStep(default),
            new RGBKeyboardBacklightAutomationStep(default),
            new RunAutomationStep(default, default, default, default, default, runAsStandardUser: true),
            new AfterburnerProfileAutomationStep(1),
            new SpectrumKeyboardBacklightBrightnessAutomationStep(0),
            new SpectrumKeyboardBacklightProfileAutomationStep(1),
            new SpectrumKeyboardBacklightImportProfileAutomationStep(default),
            new TouchpadLockAutomationStep(default),
            new TurnOffMonitorsAutomationStep(),
            new WiFiAutomationStep(default),
            new AirplaneModeAutomationStep(default),
            new WhiteKeyboardBacklightAutomationStep(default),
            new WinKeyAutomationStep(default),
            new CloseAppAutomationStep(),
            new ShowAppAutomationStep(),
            new OsdAutomationStep(default),
            new OsdLockPositionAutomationStep(default),
            new FanMaxSpeedAutomationStep(default),
        };

        var registry = IoCContainer.Resolve<IAutomationStepRegistry>();
        foreach (var extInfo in registry.Steps)
        {
            if (extInfo.Factory() is IAutomationStep step)
                steps.Add(step);
        }

        _totalAutomationStepsCount = steps.Count;

        var supportedSteps = new List<IAutomationStep>(steps.Count);
        foreach (var step in steps)
        {
            if (await IsStepSupportedAsync(step))
            {
                supportedSteps.Add(step);
            }
        }

        return [.. supportedSteps];
    }

    private static async Task<bool> IsStepSupportedAsync(IAutomationStep step)
    {
        try
        {
            return await step.IsSupportedAsync();
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Failed to check if automation step is supported. [step={step.GetType().Name}]", ex);
            return false;
        }
    }

    private AutomationPipelineControl GenerateControl(AutomationPipeline pipeline, Panel stackPanel, bool allowQuickActionAutomationStep = true)
    {
        var supportedSteps = _supportedAutomationSteps;
        if (!allowQuickActionAutomationStep)
        {
            supportedSteps = Array.FindAll(supportedSteps, s => s is not QuickActionAutomationStep);
        }

        var control = new AutomationPipelineControl(pipeline, supportedSteps, _totalAutomationStepsCount)
        {
            AllPipelines = CurrentPipelines
        };
        control.MouseRightButtonUp += (_, e) =>
        {
            ShowPipelineContextMenu(control, stackPanel);
            e.Handled = true;
        };
        control.OnChanged += (_, _) => PipelinesChanged();
        control.OnDelete += (s, _) =>
        {
            if (s is AutomationPipelineControl c)
                DeletePipeline(c, stackPanel);
        };
        return control;
    }

    private void PipelinesChanged()
    {
        _saveRevertStackPanel.Visibility = Visibility.Visible;

        // A change to one automation can start or end a loop with another, so every automation's warnings are refreshed.
        foreach (var control in PipelineControls())
            control.RefreshValidationWarnings();
    }

    private IEnumerable<AutomationPipelineControl> PipelineControls() =>
        _automaticPipelinesStackPanel.Children.OfType<AutomationPipelineControl>()
            .Concat(_manualPipelinesStackPanel.Children.OfType<AutomationPipelineControl>());

    /// <summary>All automations as currently edited. A control still loading its steps contributes its saved automation.</summary>
    private IReadOnlyList<AutomationPipeline> CurrentPipelines() =>
        [.. PipelineControls().Select(c => c.InitializedTask.IsCompleted ? c.CreateAutomationPipeline() : c.AutomationPipeline)];

    private void ShowPipelineContextMenu(AutomationPipelineControl control, Panel stackPanel)
    {
        var menuItems = new List<MenuItem>();

        var index = stackPanel.Children.IndexOf(control);
        var maxIndex = stackPanel.Children.Count - 1;

        var moveUpMenuItem = new MenuItem { SymbolIcon = SymbolRegular.ArrowUp24, Header = Resource.MoveUp };
        if (index > 0)
            moveUpMenuItem.Click += (_, _) => MovePipeline(control, stackPanel, index - 1);
        else
            moveUpMenuItem.IsEnabled = false;
        menuItems.Add(moveUpMenuItem);

        var moveDownMenuItem = new MenuItem { SymbolIcon = SymbolRegular.ArrowDown24, Header = Resource.MoveDown };
        if (index < maxIndex)
            moveDownMenuItem.Click += (_, _) => MovePipeline(control, stackPanel, index + 1);
        else
            moveDownMenuItem.IsEnabled = false;
        menuItems.Add(moveDownMenuItem);

        var renameMenuItem = new MenuItem { SymbolIcon = SymbolRegular.Edit24, Header = Resource.Rename };
        renameMenuItem.Click += async (_, _) => await RenamePipelineAsync(control);
        menuItems.Add(renameMenuItem);

        if (control.AutomationPipeline.Trigger is null)
        {
            var changeIconMenuItem = new MenuItem { SymbolIcon = SymbolRegular.Edit24, Header = Resource.AutomationPage_ChangeIcon };
            changeIconMenuItem.Click += async (_, _) => await ChangePipelineIconAsync(control);
            menuItems.Add(changeIconMenuItem);
        }

        var deleteMenuItem = new MenuItem { SymbolIcon = SymbolRegular.Delete24, Header = Resource.Delete };
        deleteMenuItem.Click += (_, _) => DeletePipeline(control, stackPanel);
        menuItems.Add(deleteMenuItem);

        control.ContextMenu = new();
        control.ContextMenu.Items.AddRange(menuItems);
        control.ContextMenu.IsOpen = true;
    }

    private void MovePipeline(UIElement control, Panel stackPanel, int index)
    {
        stackPanel.Children.Remove(control);
        stackPanel.Children.Insert(index, control);

        PipelinesChanged();
    }

    private void AddAutomaticPipeline(IAutomationPipelineTrigger trigger)
    {
        var pipeline = new AutomationPipeline(trigger);
        var control = GenerateControl(pipeline, _automaticPipelinesStackPanel);
        _automaticPipelinesStackPanel.Children.Insert(0, control);

        _noAutomaticActionsText.Visibility = _automaticPipelinesStackPanel.Children.Count < 1
            ? Visibility.Visible
            : Visibility.Collapsed;

        PipelinesChanged();
    }

    private async Task AddManualPipelineAsync()
    {
        var newName = await MessageBoxHelper.ShowInputAsync(this,
            Resource.AutomationPage_AddManualPipeline_Title,
            Resource.AutomationPage_AddManualPipeline_Placeholder);
        if (string.IsNullOrWhiteSpace(newName))
            return;

        var pipeline = new AutomationPipeline(newName);
        var control = GenerateControl(pipeline, _manualPipelinesStackPanel, false);
        _manualPipelinesStackPanel.Children.Insert(0, control);

        _noManualActionsText.Visibility = _manualPipelinesStackPanel.Children.Count < 1
            ? Visibility.Visible
            : Visibility.Collapsed;

        PipelinesChanged();
    }

    private async Task RenamePipelineAsync(AutomationPipelineControl control)
    {
        var name = control.GetName();
        var newName = await MessageBoxHelper.ShowInputAsync(this,
            Resource.AutomationPage_RenamePipeline_Title,
            Resource.AutomationPage_RenamePipeline_Placeholder,
            name,
            allowEmpty: true);

        control.SetName(newName);
    }

    private async Task ChangePipelineIconAsync(AutomationPipelineControl control)
    {
        try
        {
            var window = new SymbolRegularPicker { Owner = Window.GetWindow(this) };
            window.ShowDialog();

            var icon = await window.SymbolRegularTask;
            control.SetIcon(icon);
        }
        catch (OperationCanceledException) { }
    }

    private void DeletePipeline(UIElement control, Panel stackPanel)
    {
        stackPanel.Children.Remove(control);

        _noAutomaticActionsText.Visibility = _automaticPipelinesStackPanel.Children.Count < 1
            ? Visibility.Visible
            : Visibility.Collapsed;
        _noManualActionsText.Visibility = _manualPipelinesStackPanel.Children.Count < 1
            ? Visibility.Visible
            : Visibility.Collapsed;

        PipelinesChanged();
    }
}
