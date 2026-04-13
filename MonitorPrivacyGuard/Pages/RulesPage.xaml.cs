using System;
using System.IO;
using System.Linq;
using Microsoft.UI.Xaml;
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

    public RulesPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ToolTipService.SetToolTip(RefreshRunningAppsButton, LocalizedResources.GetString("Rules.RefreshRunningAppsTooltip"));
        ToolTipService.SetToolTip(UseRunningAppButton, LocalizedResources.GetString("Rules.UseRunningAppTooltip"));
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

        AppRule rule = RulesListView.SelectedItem as AppRule ?? new AppRule();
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
            ActivationTimeCheckBox,
            ActivationStartTimePicker,
            ActivationEndTimePicker);
        CopyConditionFromEditor(
            rule.DeactivationCondition,
            DeactivationConditionToggle,
            DeactivationMinMonitorNumberBox,
            DeactivationMaxMonitorNumberBox,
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
        UpdateColorPreview(ColorTextBox.Text.Trim());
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
            ActivationTimeCheckBox,
            ActivationStartTimePicker,
            ActivationEndTimePicker);
        LoadConditionIntoEditor(
            rule.DeactivationCondition,
            DeactivationConditionToggle,
            DeactivationMinMonitorNumberBox,
            DeactivationMaxMonitorNumberBox,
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
        if (ColorPreview is null)
        {
            return;
        }

        if (TryParseRgbColor(colorText, out byte red, out byte green, out byte blue))
        {
            ColorPreview.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, red, green, blue));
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
            ActivationTimeCheckBox,
            ActivationStartTimePicker,
            ActivationEndTimePicker);
        ResetConditionEditor(
            DeactivationConditionToggle,
            DeactivationMinMonitorNumberBox,
            DeactivationMaxMonitorNumberBox,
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
        condition.UseTimeRange = timeCheckBox.IsChecked == true;
        condition.StartMinuteOfDay = GetMinuteOfDay(startTimePicker.Time);
        condition.EndMinuteOfDay = GetMinuteOfDay(endTimePicker.Time);
    }

    private static void LoadConditionIntoEditor(
        RuleCondition condition,
        ToggleSwitch conditionToggle,
        NumberBox minMonitorNumberBox,
        NumberBox maxMonitorNumberBox,
        CheckBox timeCheckBox,
        TimePicker startTimePicker,
        TimePicker endTimePicker)
    {
        conditionToggle.IsOn = condition.Enabled;
        minMonitorNumberBox.Value = Math.Clamp(condition.MinMonitorCount, 0, MaxConditionMonitorCount);
        maxMonitorNumberBox.Value = Math.Clamp(condition.MaxMonitorCount, 0, MaxConditionMonitorCount);
        timeCheckBox.IsChecked = condition.UseTimeRange;
        startTimePicker.Time = GetTimeSpan(condition.StartMinuteOfDay);
        endTimePicker.Time = GetTimeSpan(condition.EndMinuteOfDay);
    }

    private static void ResetConditionEditor(
        ToggleSwitch conditionToggle,
        NumberBox minMonitorNumberBox,
        NumberBox maxMonitorNumberBox,
        CheckBox timeCheckBox,
        TimePicker startTimePicker,
        TimePicker endTimePicker)
    {
        conditionToggle.IsOn = false;
        minMonitorNumberBox.Value = 0;
        maxMonitorNumberBox.Value = 0;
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

