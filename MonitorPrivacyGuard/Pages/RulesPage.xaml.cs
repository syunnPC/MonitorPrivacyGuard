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
    public RulesPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        RefreshRules();
        RefreshScreens();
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
        RulesListView.SelectedItem = null;
        DisplayNameTextBox.Text = string.Empty;
        ExePathTextBox.Text = string.Empty;
        ListModeComboBox.SelectedIndex = 1;
        EffectTypeComboBox.SelectedIndex = 0;
        ColorTextBox.Text = "#101010";
        OpacitySlider.Value = 230;
        BlurRadiusSlider.Value = 24;
        ScreenListView.SelectedItems.Clear();
        UpdateColorPreview("#101010");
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
            ServiceLocator.Log.Warning("UI", "実行ファイルが指定されていません");
            return;
        }

        AppRule rule = RulesListView.SelectedItem as AppRule ?? new AppRule();
        rule.DisplayName = string.IsNullOrWhiteSpace(DisplayNameTextBox.Text)
            ? Path.GetFileNameWithoutExtension(executablePath)
            : DisplayNameTextBox.Text.Trim();
        rule.ExecutablePath = executablePath;
        rule.ListMode = ListModeComboBox.SelectedIndex == 0 ? ListMode.Whitelist : ListMode.Blacklist;
        rule.EffectType = (EffectType)Math.Max(0, EffectTypeComboBox.SelectedIndex);
        rule.EffectParameters.SolidColor = string.IsNullOrWhiteSpace(ColorTextBox.Text) ? "#101010" : ColorTextBox.Text.Trim();
        rule.EffectParameters.Opacity = (byte)Math.Clamp((int)Math.Round(OpacitySlider.Value), 0, 255);
        rule.EffectParameters.BlurRadius = Math.Clamp((int)Math.Round(BlurRadiusSlider.Value), 0, 128);
        rule.TargetScreens = ScreenListView.SelectedItems.OfType<ScreenDescriptor>()
            .Select(screen => screen.ScreenId)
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
            OpacityLabel.Text = $"不透明度: {(int)Math.Round(e.NewValue)}";
        }
    }

    private void BlurRadiusSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (BlurRadiusLabel is not null)
        {
            BlurRadiusLabel.Text = $"ぼかし半径: {(int)Math.Round(e.NewValue)}";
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
        EffectTypeComboBox.SelectedIndex = (int)rule.EffectType;
        ColorTextBox.Text = rule.EffectParameters.SolidColor;
        OpacitySlider.Value = rule.EffectParameters.Opacity;
        BlurRadiusSlider.Value = Math.Clamp(rule.EffectParameters.BlurRadius, 0, 128);
        ScreenListView.SelectedItems.Clear();
        UpdateColorPreview(rule.EffectParameters.SolidColor);

        foreach (ScreenDescriptor screen in ScreenListView.Items.OfType<ScreenDescriptor>())
        {
            if (rule.TargetScreens.Contains(screen.ScreenId, StringComparer.OrdinalIgnoreCase))
            {
                ScreenListView.SelectedItems.Add(screen);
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

    private void RefreshScreens()
    {
        ScreenListView.ItemsSource = ServiceLocator.Engine.GetScreens();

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

        try
        {
            if (colorText.Length is 7 && colorText.StartsWith('#'))
            {
                byte r = Convert.ToByte(colorText.Substring(1, 2), 16);
                byte g = Convert.ToByte(colorText.Substring(3, 2), 16);
                byte b = Convert.ToByte(colorText.Substring(5, 2), 16);
                ColorPreview.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, r, g, b));
            }
        }
        catch
        {
            // 無効な色文字列は無視
        }
    }
}
