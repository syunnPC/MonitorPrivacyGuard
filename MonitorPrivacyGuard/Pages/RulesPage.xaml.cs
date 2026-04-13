using System;
using System.IO;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using MonitorPrivacyGuard.Models;
using MonitorPrivacyGuard.Services;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace MonitorPrivacyGuard.Pages;

public sealed partial class RulesPage : Page
{
    private const string DefaultSolidColor = "#101010";
    private const byte DefaultOpacity = 230;
    private const int DefaultBlurRadius = 24;
    private const int MaxBlurRadius = 128;
    private const int MaxConditionMonitorCount = 64;
    private const int MinutesPerDay = 24 * 60;
    private const double VerticalRulesLayoutMaxWidth = 920.0;
    private const double CompactEditorMaxWidth = 760.0;
    private const double CompactRuleActionMaxWidth = 560.0;
    private const double CompactRulesListMaxHeight = 240.0;

    private static readonly GridLength CollapsedColumnWidth = new(0.0);
    private static readonly GridLength RuleListColumnWidth = new(0.36, GridUnitType.Star);
    private static readonly GridLength StarColumnWidth = new(1.0, GridUnitType.Star);

    private bool _isUpdatingColorEditor;

    public RulesPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        string refreshRunningAppsText = LocalizedResources.GetString("Rules.RefreshRunningAppsTooltip");
        string useRunningAppText = LocalizedResources.GetString("Rules.UseRunningAppTooltip");
        ToolTipService.SetToolTip(RefreshRunningAppsButton, refreshRunningAppsText);
        ToolTipService.SetToolTip(UseRunningAppButton, useRunningAppText);
        AutomationProperties.SetName(RefreshRunningAppsButton, refreshRunningAppsText);
        AutomationProperties.SetName(UseRunningAppButton, useRunningAppText);
        RefreshRules();
        RefreshMonitors();
        RefreshRunningApps();
    }

    private void RulesListViewSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (RulesListView.SelectedItem is AppRule rule)
        {
            LoadRuleIntoEditor(rule);
        }
    }

    private void NewRuleButtonClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        ResetEditor();
    }

    private void DeleteRuleButtonClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (RulesListView.SelectedItem is not AppRule selectedRule)
        {
            return;
        }

        ServiceLocator.Configuration.Rules.Remove(selectedRule);
        RulesListView.SelectedItem = null;
        RefreshRules();
        ServiceLocator.SaveAndApplyConfiguration();
    }

    private void RefreshRunningAppsButtonClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        RefreshRunningApps();
    }

    private void UseRunningAppButtonClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (RunningAppsComboBox.SelectedItem is RunningWindowInfo window)
        {
            DisplayNameTextBox.Text = window.DisplayName;
            ExePathTextBox.Text = window.ExecutablePath;
        }
    }

    private async void BrowseExeButtonClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        FileOpenPicker picker = new()
        {
            SuggestedStartLocation = PickerLocationId.ComputerFolder
        };

        picker.FileTypeFilter.Add(".exe");

        IntPtr hwnd = App.MainWindowHandle;
        InitializeWithWindow.Initialize(picker, hwnd);

        Windows.Storage.StorageFile? file = await picker.PickSingleFileAsync();
        if (file is not null)
        {
            ExePathTextBox.Text = file.Path;
            if (string.IsNullOrWhiteSpace(DisplayNameTextBox.Text))
            {
                DisplayNameTextBox.Text = Path.GetFileNameWithoutExtension(file.Path);
            }
        }
    }

    private void ApplyRuleButtonClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        string executablePath = ExePathTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            ServiceLocator.Log.Warning("UI", LocalizedResources.GetString("Rules.Log.ExecutablePathMissing"));
            return;
        }

        AppRule? selectedRule = RulesListView.SelectedItem as AppRule;
        AppRule? existingRule = FindRuleByExecutablePath(executablePath, selectedRule);
        AppRule rule = existingRule ?? selectedRule ?? new AppRule();
        bool removeSelectedRule = selectedRule is not null &&
            existingRule is not null &&
            !ReferenceEquals(selectedRule, existingRule);

        rule.DisplayName = string.IsNullOrWhiteSpace(DisplayNameTextBox.Text)
            ? Path.GetFileNameWithoutExtension(executablePath)
            : DisplayNameTextBox.Text.Trim();
        rule.ExecutablePath = executablePath;
        rule.ListMode = ListModeComboBox.SelectedIndex == 0 ? ListMode.Whitelist : ListMode.Blacklist;
        rule.EffectType = (EffectType)Math.Clamp(EffectTypeComboBox.SelectedIndex, 0, (int)EffectType.PseudoTransparentExperimental);
        rule.EffectParameters.SolidColor = NormalizeColorText(ColorTextBox.Text);
        rule.EffectParameters.Opacity = (byte)Math.Clamp((int)Math.Round(OpacitySlider.Value), 0, 255);
        rule.EffectParameters.BlurRadius = Math.Clamp((int)Math.Round(BlurRadiusSlider.Value), 0, MaxBlurRadius);
        rule.TargetMonitors = MonitorListView.SelectedItems.OfType<MonitorDescriptor>()
            .Select(screen => screen.MonitorId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        CopyConditionFromEditor(
            rule.ActivationCondition,
            ActivationConditionToggle,
            ActivationMinMonitorNumberBox,
            ActivationMaxMonitorNumberBox,
            ActivationDuplicateDisplayCheckBox,
            ActivationTargetMonitorDuplicatedCheckBox,
            ActivationTimeCheckBox,
            ActivationStartTimePicker,
            ActivationEndTimePicker);
        CopyConditionFromEditor(
            rule.DeactivationCondition,
            DeactivationConditionToggle,
            DeactivationMinMonitorNumberBox,
            DeactivationMaxMonitorNumberBox,
            DeactivationDuplicateDisplayCheckBox,
            DeactivationTargetMonitorDuplicatedCheckBox,
            DeactivationTimeCheckBox,
            DeactivationStartTimePicker,
            DeactivationEndTimePicker);

        if (CanConditionsOverlap(rule.ActivationCondition, rule.DeactivationCondition))
        {
            ShowWarningInfoBar("Rules.Warning.ConditionConflictMessage");
            ServiceLocator.Log.Warning(
                "UI",
                LocalizedResources.Format("Rules.Log.ConditionConflictFormat", rule.DisplayName));
        }
        else
        {
            RulesWarningInfoBar.IsOpen = false;
        }

        if (removeSelectedRule)
        {
            ServiceLocator.Configuration.Rules.Remove(selectedRule!);
        }

        if (!ServiceLocator.Configuration.Rules.Contains(rule))
        {
            ServiceLocator.Configuration.Rules.Add(rule);
        }

        RefreshRules();
        RulesListView.SelectedItem = rule;
        ServiceLocator.SaveAndApplyConfiguration();
    }

    private void EvaluateButtonClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        ServiceLocator.Engine.RequestEvaluation();
    }

    private void OpacitySliderValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        _ = sender;
        if (OpacityLabel is not null)
        {
            OpacityLabel.Text = LocalizedResources.Format("Rules.OpacityLabelFormat", (int)Math.Round(e.NewValue));
        }
    }

    private void BlurRadiusSliderValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        _ = sender;
        if (BlurRadiusLabel is not null)
        {
            BlurRadiusLabel.Text = LocalizedResources.Format("Rules.BlurRadiusLabelFormat", (int)Math.Round(e.NewValue));
        }
    }

    private void ColorTextBoxTextChanged(object sender, TextChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (_isUpdatingColorEditor)
        {
            return;
        }

        UpdateColorPreview(ColorTextBox.Text.Trim());
    }

    private void RulesLayoutGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _ = sender;
        bool useVerticalMasterDetails = e.NewSize.Width < VerticalRulesLayoutMaxWidth;
        bool useCompactEditor = e.NewSize.Width < CompactEditorMaxWidth;

        ApplyMasterDetailsLayout(useVerticalMasterDetails);
        ApplyListEffectLayout(useCompactEditor);
        ApplyEffectParametersLayout(useCompactEditor);
        ApplyConditionsLayout(useCompactEditor);
        RuleActionButtonsPanel.Orientation = e.NewSize.Width < CompactRuleActionMaxWidth
            ? Orientation.Vertical
            : Orientation.Horizontal;
    }

    private void ApplyMasterDetailsLayout(bool useVerticalLayout)
    {
        if (useVerticalLayout)
        {
            RulesLayoutGrid.ColumnSpacing = 0;
            RulesListColumn.Width = StarColumnWidth;
            RulesListColumn.MinWidth = 0;
            RulesListColumn.MaxWidth = double.PositiveInfinity;
            RuleEditorColumn.Width = CollapsedColumnWidth;
            RulesListView.MaxHeight = CompactRulesListMaxHeight;

            Grid.SetRow(RulesListPane, 0);
            Grid.SetRowSpan(RulesListPane, 1);
            Grid.SetColumn(RulesListPane, 0);
            Grid.SetColumnSpan(RulesListPane, 1);
            Grid.SetRow(RuleEditorPane, 1);
            Grid.SetRowSpan(RuleEditorPane, 1);
            Grid.SetColumn(RuleEditorPane, 0);
            Grid.SetColumnSpan(RuleEditorPane, 1);
            return;
        }

        RulesLayoutGrid.ColumnSpacing = 24;
        RulesListColumn.Width = RuleListColumnWidth;
        RulesListColumn.MinWidth = 260;
        RulesListColumn.MaxWidth = 380;
        RuleEditorColumn.Width = StarColumnWidth;
        RulesListView.MaxHeight = double.PositiveInfinity;

        Grid.SetRow(RulesListPane, 0);
        Grid.SetRowSpan(RulesListPane, 2);
        Grid.SetColumn(RulesListPane, 0);
        Grid.SetColumnSpan(RulesListPane, 1);
        Grid.SetRow(RuleEditorPane, 0);
        Grid.SetRowSpan(RuleEditorPane, 2);
        Grid.SetColumn(RuleEditorPane, 1);
        Grid.SetColumnSpan(RuleEditorPane, 1);
    }

    private void ApplyListEffectLayout(bool useVerticalLayout)
    {
        ApplyGridChildLayout(ListModePanel, row: 0, column: 0, columnSpan: useVerticalLayout ? 2 : 1);
        ApplyGridChildLayout(
            EffectTypePanel,
            row: useVerticalLayout ? 1 : 0,
            column: useVerticalLayout ? 0 : 1,
            columnSpan: useVerticalLayout ? 2 : 1);
        ListEffectGrid.ColumnSpacing = useVerticalLayout ? 0 : 16;
    }

    private void ApplyEffectParametersLayout(bool useVerticalLayout)
    {
        ApplyGridChildLayout(FillColorPanel, row: 0, column: 0, columnSpan: useVerticalLayout ? 3 : 1);
        ApplyGridChildLayout(
            OpacityPanel,
            row: useVerticalLayout ? 1 : 0,
            column: useVerticalLayout ? 0 : 1,
            columnSpan: useVerticalLayout ? 3 : 1);
        ApplyGridChildLayout(
            BlurRadiusPanel,
            row: useVerticalLayout ? 2 : 0,
            column: useVerticalLayout ? 0 : 2,
            columnSpan: useVerticalLayout ? 3 : 1);
        EffectParametersGrid.ColumnSpacing = useVerticalLayout ? 0 : 16;
    }

    private void ApplyConditionsLayout(bool useVerticalLayout)
    {
        ApplyGridChildLayout(ActivationConditionPanel, row: 0, column: 0, columnSpan: useVerticalLayout ? 2 : 1);
        ApplyGridChildLayout(
            DeactivationConditionPanel,
            row: useVerticalLayout ? 1 : 0,
            column: useVerticalLayout ? 0 : 1,
            columnSpan: useVerticalLayout ? 2 : 1);
        ConditionsGrid.ColumnSpacing = useVerticalLayout ? 0 : 16;
    }

    private static void ApplyGridChildLayout(FrameworkElement element, int row, int column, int columnSpan)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        Grid.SetColumnSpan(element, columnSpan);
    }

    private void SolidColorPickerColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        _ = sender;
        if (_isUpdatingColorEditor)
        {
            return;
        }

        SetColorEditorColor(args.NewColor, updateText: true);
    }

    private void LoadRuleIntoEditor(AppRule rule)
    {
        DisplayNameTextBox.Text = rule.DisplayName;
        ExePathTextBox.Text = rule.ExecutablePath;
        ListModeComboBox.SelectedIndex = rule.ListMode == ListMode.Whitelist ? 0 : 1;
        int maxEffectTypeIndex = Math.Max(0, EffectTypeComboBox.Items.Count - 1);
        EffectTypeComboBox.SelectedIndex = Math.Clamp((int)rule.EffectType, 0, maxEffectTypeIndex);
        ColorTextBox.Text = NormalizeColorText(rule.EffectParameters.SolidColor);
        OpacitySlider.Value = rule.EffectParameters.Opacity;
        BlurRadiusSlider.Value = Math.Clamp(rule.EffectParameters.BlurRadius, 0, MaxBlurRadius);
        LoadConditionIntoEditor(
            rule.ActivationCondition,
            ActivationConditionToggle,
            ActivationMinMonitorNumberBox,
            ActivationMaxMonitorNumberBox,
            ActivationDuplicateDisplayCheckBox,
            ActivationTargetMonitorDuplicatedCheckBox,
            ActivationTimeCheckBox,
            ActivationStartTimePicker,
            ActivationEndTimePicker);
        LoadConditionIntoEditor(
            rule.DeactivationCondition,
            DeactivationConditionToggle,
            DeactivationMinMonitorNumberBox,
            DeactivationMaxMonitorNumberBox,
            DeactivationDuplicateDisplayCheckBox,
            DeactivationTargetMonitorDuplicatedCheckBox,
            DeactivationTimeCheckBox,
            DeactivationStartTimePicker,
            DeactivationEndTimePicker);
        MonitorListView.SelectedItems.Clear();
        UpdateConditionWarning(rule.ActivationCondition, rule.DeactivationCondition);
        UpdateColorPreview(ColorTextBox.Text);

        foreach (MonitorDescriptor screen in MonitorListView.Items.OfType<MonitorDescriptor>())
        {
            if (screen.IdentityKeys.Any(key => rule.TargetMonitors.Contains(key, StringComparer.OrdinalIgnoreCase)))
            {
                MonitorListView.SelectedItems.Add(screen);
            }
        }
    }

    private void RefreshRules()
    {
        AppRule? selectedRule = RulesListView.SelectedItem as AppRule;
        RulesListView.ItemsSource = null;
        RulesListView.ItemsSource = ServiceLocator.Configuration.Rules;

        if (selectedRule is not null && ServiceLocator.Configuration.Rules.Contains(selectedRule))
        {
            RulesListView.SelectedItem = selectedRule;
        }
    }

    private static AppRule? FindRuleByExecutablePath(string executablePath, AppRule? excludedRule)
    {
        return ServiceLocator.Configuration.Rules.FirstOrDefault(rule =>
            !ReferenceEquals(rule, excludedRule) &&
            ExecutablePathComparer.Equals(rule.ExecutablePath, executablePath));
    }

    private void RefreshRunningApps()
    {
        RunningAppsComboBox.ItemsSource = ServiceLocator.Engine.GetRunningWindows();
    }

    private void RefreshMonitors()
    {
        MonitorListView.ItemsSource = ServiceLocator.GetMonitors();

        if (RulesListView.SelectedItem is AppRule rule)
        {
            LoadRuleIntoEditor(rule);
        }
    }

    private void UpdateColorPreview(string colorText)
    {
        if (TryParseRgbColor(colorText, out byte red, out byte green, out byte blue))
        {
            SetColorEditorColor(Windows.UI.Color.FromArgb(255, red, green, blue), updateText: false);
        }
    }

    private void SetColorEditorColor(Windows.UI.Color color, bool updateText)
    {
        _isUpdatingColorEditor = true;
        try
        {
            if (ColorPreview is not null)
            {
                ColorPreview.Background = new SolidColorBrush(color);
            }

            if (SolidColorPicker is not null)
            {
                SolidColorPicker.Color = color;
            }

            if (updateText && ColorTextBox is not null)
            {
                ColorTextBox.Text = FormatRgbColor(color);
            }
        }
        finally
        {
            _isUpdatingColorEditor = false;
        }
    }

    private void ResetEditor()
    {
        RulesListView.SelectedItem = null;
        DisplayNameTextBox.Text = string.Empty;
        ExePathTextBox.Text = string.Empty;
        ListModeComboBox.SelectedIndex = 1;
        EffectTypeComboBox.SelectedIndex = 0;
        ColorTextBox.Text = DefaultSolidColor;
        OpacitySlider.Value = DefaultOpacity;
        BlurRadiusSlider.Value = DefaultBlurRadius;
        ResetConditionEditor(
            ActivationConditionToggle,
            ActivationMinMonitorNumberBox,
            ActivationMaxMonitorNumberBox,
            ActivationDuplicateDisplayCheckBox,
            ActivationTargetMonitorDuplicatedCheckBox,
            ActivationTimeCheckBox,
            ActivationStartTimePicker,
            ActivationEndTimePicker);
        ResetConditionEditor(
            DeactivationConditionToggle,
            DeactivationMinMonitorNumberBox,
            DeactivationMaxMonitorNumberBox,
            DeactivationDuplicateDisplayCheckBox,
            DeactivationTargetMonitorDuplicatedCheckBox,
            DeactivationTimeCheckBox,
            DeactivationStartTimePicker,
            DeactivationEndTimePicker);
        MonitorListView.SelectedItems.Clear();
        RulesWarningInfoBar.IsOpen = false;
        UpdateColorPreview(DefaultSolidColor);
    }

    private static void CopyConditionFromEditor(
        RuleCondition condition,
        ToggleSwitch conditionToggle,
        NumberBox minMonitorNumberBox,
        NumberBox maxMonitorNumberBox,
        CheckBox duplicateDisplayCheckBox,
        CheckBox targetMonitorDuplicatedCheckBox,
        CheckBox timeCheckBox,
        TimePicker startTimePicker,
        TimePicker endTimePicker)
    {
        int minMonitorCount = GetConditionMonitorCount(minMonitorNumberBox);
        int maxMonitorCount = GetConditionMonitorCount(maxMonitorNumberBox);
        if (minMonitorCount > 0 && maxMonitorCount > 0 && maxMonitorCount < minMonitorCount)
        {
            maxMonitorCount = minMonitorCount;
        }

        condition.Enabled = conditionToggle.IsOn;
        condition.MinMonitorCount = minMonitorCount;
        condition.MaxMonitorCount = maxMonitorCount;
        condition.RequireDuplicateDisplay = duplicateDisplayCheckBox.IsChecked == true;
        condition.RequireTargetMonitorDuplicated = targetMonitorDuplicatedCheckBox.IsChecked == true;
        condition.UseTimeRange = timeCheckBox.IsChecked == true;
        condition.StartMinuteOfDay = GetMinuteOfDay(startTimePicker.Time);
        condition.EndMinuteOfDay = GetMinuteOfDay(endTimePicker.Time);
    }

    private static void LoadConditionIntoEditor(
        RuleCondition condition,
        ToggleSwitch conditionToggle,
        NumberBox minMonitorNumberBox,
        NumberBox maxMonitorNumberBox,
        CheckBox duplicateDisplayCheckBox,
        CheckBox targetMonitorDuplicatedCheckBox,
        CheckBox timeCheckBox,
        TimePicker startTimePicker,
        TimePicker endTimePicker)
    {
        conditionToggle.IsOn = condition.Enabled;
        minMonitorNumberBox.Value = Math.Clamp(condition.MinMonitorCount, 0, MaxConditionMonitorCount);
        maxMonitorNumberBox.Value = Math.Clamp(condition.MaxMonitorCount, 0, MaxConditionMonitorCount);
        duplicateDisplayCheckBox.IsChecked = condition.RequireDuplicateDisplay;
        targetMonitorDuplicatedCheckBox.IsChecked = condition.RequireTargetMonitorDuplicated;
        timeCheckBox.IsChecked = condition.UseTimeRange;
        startTimePicker.Time = GetTimeSpan(condition.StartMinuteOfDay);
        endTimePicker.Time = GetTimeSpan(condition.EndMinuteOfDay);
    }

    private static void ResetConditionEditor(
        ToggleSwitch conditionToggle,
        NumberBox minMonitorNumberBox,
        NumberBox maxMonitorNumberBox,
        CheckBox duplicateDisplayCheckBox,
        CheckBox targetMonitorDuplicatedCheckBox,
        CheckBox timeCheckBox,
        TimePicker startTimePicker,
        TimePicker endTimePicker)
    {
        conditionToggle.IsOn = false;
        minMonitorNumberBox.Value = 0;
        maxMonitorNumberBox.Value = 0;
        duplicateDisplayCheckBox.IsChecked = false;
        targetMonitorDuplicatedCheckBox.IsChecked = false;
        timeCheckBox.IsChecked = false;
        startTimePicker.Time = TimeSpan.Zero;
        endTimePicker.Time = TimeSpan.Zero;
    }

    private static int GetConditionMonitorCount(NumberBox numberBox)
    {
        if (double.IsNaN(numberBox.Value))
        {
            return 0;
        }

        return Math.Clamp((int)Math.Round(numberBox.Value), 0, MaxConditionMonitorCount);
    }

    private static bool CanConditionsOverlap(RuleCondition activationCondition, RuleCondition deactivationCondition)
    {
        return activationCondition.Enabled &&
            deactivationCondition.Enabled &&
            MonitorCountRangesOverlap(activationCondition, deactivationCondition) &&
            TimeRangesOverlap(activationCondition, deactivationCondition);
    }

    private static bool MonitorCountRangesOverlap(RuleCondition firstCondition, RuleCondition secondCondition)
    {
        int firstMin = Math.Clamp(firstCondition.MinMonitorCount, 0, MaxConditionMonitorCount);
        int firstMax = GetEffectiveMaxMonitorCount(firstCondition.MaxMonitorCount);
        int secondMin = Math.Clamp(secondCondition.MinMonitorCount, 0, MaxConditionMonitorCount);
        int secondMax = GetEffectiveMaxMonitorCount(secondCondition.MaxMonitorCount);

        return Math.Max(firstMin, secondMin) <= Math.Min(firstMax, secondMax);
    }

    private static int GetEffectiveMaxMonitorCount(int maxMonitorCount)
    {
        int clampedMaxMonitorCount = Math.Clamp(maxMonitorCount, 0, MaxConditionMonitorCount);
        return clampedMaxMonitorCount == 0 ? MaxConditionMonitorCount : clampedMaxMonitorCount;
    }

    private static bool TimeRangesOverlap(RuleCondition firstCondition, RuleCondition secondCondition)
    {
        for (int minute = 0; minute < MinutesPerDay; minute++)
        {
            if (MatchesTimeRange(firstCondition, minute) && MatchesTimeRange(secondCondition, minute))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesTimeRange(RuleCondition condition, int minuteOfDay)
    {
        if (!condition.UseTimeRange)
        {
            return true;
        }

        int current = Math.Clamp(minuteOfDay, 0, MinutesPerDay - 1);
        int start = Math.Clamp(condition.StartMinuteOfDay, 0, MinutesPerDay - 1);
        int end = Math.Clamp(condition.EndMinuteOfDay, 0, MinutesPerDay - 1);
        if (start == end)
        {
            return true;
        }

        return start < end
            ? current >= start && current < end
            : current >= start || current < end;
    }

    private static int GetMinuteOfDay(TimeSpan time)
    {
        return Math.Clamp((int)Math.Round(time.TotalMinutes), 0, MinutesPerDay - 1);
    }

    private static TimeSpan GetTimeSpan(int minuteOfDay)
    {
        return TimeSpan.FromMinutes(Math.Clamp(minuteOfDay, 0, MinutesPerDay - 1));
    }

    private static string NormalizeColorText(string colorText)
    {
        return TryParseRgbColor(colorText, out byte red, out byte green, out byte blue)
            ? $"#{red:X2}{green:X2}{blue:X2}"
            : DefaultSolidColor;
    }

    private static string FormatRgbColor(Windows.UI.Color color)
    {
        return $"#{color.R:X2}{color.G:X2}{color.B:X2}";
    }

    private static bool TryParseRgbColor(string colorText, out byte red, out byte green, out byte blue)
    {
        red = 0;
        green = 0;
        blue = 0;
        if (string.IsNullOrWhiteSpace(colorText))
        {
            return false;
        }

        ReadOnlySpan<char> value = colorText.AsSpan().Trim();
        if (value.Length == 7 && value[0] == '#')
        {
            return byte.TryParse(value.Slice(1, 2), System.Globalization.NumberStyles.AllowHexSpecifier, provider: null, out red) &&
                byte.TryParse(value.Slice(3, 2), System.Globalization.NumberStyles.AllowHexSpecifier, provider: null, out green) &&
                byte.TryParse(value.Slice(5, 2), System.Globalization.NumberStyles.AllowHexSpecifier, provider: null, out blue);
        }

        if (value.Length == 4 && value[0] == '#')
        {
            if (!TryParseHexNibble(value[1], out byte redNibble) ||
                !TryParseHexNibble(value[2], out byte greenNibble) ||
                !TryParseHexNibble(value[3], out byte blueNibble))
            {
                return false;
            }

            red = (byte)((redNibble << 4) | redNibble);
            green = (byte)((greenNibble << 4) | greenNibble);
            blue = (byte)((blueNibble << 4) | blueNibble);
            return true;
        }

        return false;
    }

    private static bool TryParseHexNibble(char value, out byte nibble)
    {
        nibble = value switch
        {
            >= '0' and <= '9' => (byte)(value - '0'),
            >= 'A' and <= 'F' => (byte)(value - 'A' + 10),
            >= 'a' and <= 'f' => (byte)(value - 'a' + 10),
            _ => byte.MaxValue
        };

        return nibble != byte.MaxValue;
    }

    private void ShowWarningInfoBar(string messageResourceKey)
    {
        RulesWarningInfoBar.Title = LocalizedResources.GetString("Rules.Warning.Title");
        RulesWarningInfoBar.Message = LocalizedResources.GetString(messageResourceKey);
        RulesWarningInfoBar.IsOpen = true;
    }

    private void UpdateConditionWarning(RuleCondition activationCondition, RuleCondition deactivationCondition)
    {
        if (CanConditionsOverlap(activationCondition, deactivationCondition))
        {
            ShowWarningInfoBar("Rules.Warning.ConditionConflictMessage");
        }
        else
        {
            RulesWarningInfoBar.IsOpen = false;
        }
    }
}

