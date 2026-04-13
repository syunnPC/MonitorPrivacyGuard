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

    private void RulesListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RulesListView.SelectedItem is AppRule rule)
        {
            LoadRuleIntoEditor(rule);
        }
    }

    private void NewRuleButton_Click(object sender, RoutedEventArgs e)
    {
        ResetEditor();
    }

    private void DeleteRuleButton_Click(object sender, RoutedEventArgs e)
    {
        if (RulesListView.SelectedItem is not AppRule selectedRule)
        {
            return;
        }

        ServiceLocator.Configuration.Rules.Remove(selectedRule);
        RulesListView.SelectedItem = null;
        RefreshRules();
        ServiceLocator.SaveAndApplyConfiguration();
    }

    private void RefreshRunningAppsButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshRunningApps();
    }

    private void UseRunningAppButton_Click(object sender, RoutedEventArgs e)
    {
        if (RunningAppsComboBox.SelectedItem is RunningWindowInfo window)
        {
            DisplayNameTextBox.Text = window.DisplayName;
            ExePathTextBox.Text = window.ExecutablePath;
        }
    }

    private async void BrowseExeButton_Click(object sender, RoutedEventArgs e)
    {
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

    private void ApplyRuleButton_Click(object sender, RoutedEventArgs e)
    {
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

        if (!ServiceLocator.Configuration.Rules.Contains(rule))
        {
            ServiceLocator.Configuration.Rules.Add(rule);
        }

        RefreshRules();
        RulesListView.SelectedItem = rule;
        ServiceLocator.SaveAndApplyConfiguration();
    }

    private void EvaluateButton_Click(object sender, RoutedEventArgs e)
    {
        ServiceLocator.Engine.RequestEvaluation();
    }

    private void OpacitySlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (OpacityLabel is not null)
        {
            OpacityLabel.Text = LocalizedResources.Format("Rules.OpacityLabelFormat", (int)Math.Round(e.NewValue));
        }
    }

    private void BlurRadiusSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (BlurRadiusLabel is not null)
        {
            BlurRadiusLabel.Text = LocalizedResources.Format("Rules.BlurRadiusLabelFormat", (int)Math.Round(e.NewValue));
        }
    }

    private void ColorTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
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
        MonitorListView.SelectedItems.Clear();
        UpdateColorPreview(ColorTextBox.Text);

        foreach (MonitorDescriptor screen in MonitorListView.Items.OfType<MonitorDescriptor>())
        {
            if (rule.TargetMonitors.Contains(screen.MonitorId, StringComparer.OrdinalIgnoreCase))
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
        MonitorListView.ItemsSource = ServiceLocator.Engine.GetMonitors();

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
        MonitorListView.SelectedItems.Clear();
        UpdateColorPreview(DefaultSolidColor);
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
}
