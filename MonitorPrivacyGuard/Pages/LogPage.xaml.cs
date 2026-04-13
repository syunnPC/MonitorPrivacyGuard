using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MonitorPrivacyGuard.Models;
using MonitorPrivacyGuard.Services;

namespace MonitorPrivacyGuard.Pages;

public sealed partial class LogPage : Page
{
    private const double VerticalLogFilterMaxWidth = 620.0;

    private readonly List<GuardLogEntry> _allEntries = [];
    private readonly HashSet<string> _knownModules = [];

    private GuardLogLevel? _levelFilter;
    private string? _moduleFilter;
    private readonly bool _isInitialized;

    public LogPage()
    {
        InitializeComponent();
        _isInitialized = true;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ServiceLocator.Log.EntryWritten += LogEntryWritten;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ServiceLocator.Log.EntryWritten -= LogEntryWritten;
    }

    private void LogEntryWritten(object? sender, GuardLogEntry entry)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _allEntries.Insert(0, entry);
            while (_allEntries.Count > 500)
            {
                _allEntries.RemoveAt(_allEntries.Count - 1);
            }

            // モジュールフィルタ一覧の更新
            if (!_knownModules.Contains(entry.Module))
            {
                _knownModules.Add(entry.Module);
                ModuleFilterComboBox.Items.Add(new ComboBoxItem { Content = entry.Module });
            }

            // フィルタチェック
            if (MatchesFilter(entry))
            {
                LogListView.Items.Insert(0, entry);
                while (LogListView.Items.Count > 500)
                {
                    LogListView.Items.RemoveAt(LogListView.Items.Count - 1);
                }
            }
        });
    }

    private void LevelFilterComboBoxSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (!_isInitialized)
        {
            return;
        }

        _levelFilter = LevelFilterComboBox.SelectedIndex switch
        {
            1 => GuardLogLevel.Trace,
            2 => GuardLogLevel.Info,
            3 => GuardLogLevel.Warning,
            4 => GuardLogLevel.Error,
            5 => GuardLogLevel.Critical,
            _ => null
        };

        ApplyFilter();
    }

    private void ModuleFilterComboBoxSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (!_isInitialized)
        {
            return;
        }

        if (ModuleFilterComboBox.SelectedIndex <= 0)
        {
            _moduleFilter = null;
            ApplyFilter();
            return;
        }

        if (ModuleFilterComboBox.SelectedItem is ComboBoxItem item)
        {
            string text = item.Content?.ToString() ?? string.Empty;
            _moduleFilter = string.IsNullOrWhiteSpace(text) ? null : text;
        }

        ApplyFilter();
    }

    private void ClearLogButtonClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        _allEntries.Clear();
        LogListView.Items.Clear();
    }

    private void LogLayoutGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _ = sender;
        LogFilterPanel.Orientation = e.NewSize.Width < VerticalLogFilterMaxWidth
            ? Orientation.Vertical
            : Orientation.Horizontal;
    }

    private bool MatchesFilter(GuardLogEntry entry)
    {
        if (_levelFilter.HasValue && entry.Level != _levelFilter.Value)
        {
            return false;
        }

        if (_moduleFilter is not null && entry.Module != _moduleFilter)
        {
            return false;
        }

        return true;
    }

    private void ApplyFilter()
    {
        if (!_isInitialized)
        {
            return;
        }

        LogListView.Items.Clear();
        foreach (GuardLogEntry entry in _allEntries.Where(MatchesFilter).Take(500))
        {
            LogListView.Items.Add(entry);
        }
    }
}

