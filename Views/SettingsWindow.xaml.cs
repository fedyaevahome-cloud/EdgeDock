using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Navigation;
using System.Windows.Threading;
using EdgeDock.Models;
using EdgeDock.Services;
using Microsoft.Win32;

namespace EdgeDock.Views;

public partial class SettingsWindow : Window
{
    private AppConfig _workingConfig;
    private readonly Action<AppConfig> _onApplyAndSave;
    private readonly Action _onExitApp;
    private readonly DispatcherTimer _saveDebounceTimer;
    private bool _isLoading = true;
    private bool _hasPendingSave;

    public SettingsWindow(
        AppConfig currentConfig,
        Action<AppConfig> onApplyAndSave,
        Action onExitApp)
    {
        _isLoading = true;
        _workingConfig = currentConfig;
        _onApplyAndSave = onApplyAndSave;
        _onExitApp = onExitApp;

        _saveDebounceTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(180)
        };
        _saveDebounceTimer.Tick += (_, _) =>
        {
            _saveDebounceTimer.Stop();
            FlushSave();
        };

        InitializeComponent();

        SourceInitialized += (_, _) => Win11Interop.ApplyWindows11Style(this, isDark: true, useAcrylic: false);
        Closed += (_, _) =>
        {
            _saveDebounceTimer.Stop();
            if (_hasPendingSave)
                FlushSave();
        };
        LoadValues();
    }

    private void LoadValues()
    {
        _isLoading = true;
        try
        {
            EdgeLeftRadio.IsChecked = _workingConfig.Edge == DockEdge.Left;
            EdgeRightRadio.IsChecked = _workingConfig.Edge == DockEdge.Right;

            for (int i = 0; i < LayoutCombo.Items.Count; i++)
            {
                if (LayoutCombo.Items[i] is ComboBoxItem item &&
                    string.Equals(item.Tag?.ToString(), _workingConfig.Layout.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    LayoutCombo.SelectedIndex = i;
                    break;
                }
            }

            for (int i = 0; i < GlassStyleCombo.Items.Count; i++)
            {
                if (GlassStyleCombo.Items[i] is ComboBoxItem gi &&
                    string.Equals(gi.Tag?.ToString(), _workingConfig.GlassStyle.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    GlassStyleCombo.SelectedIndex = i;
                    break;
                }
            }

            TaskbarColorRadio.IsChecked = _workingConfig.ColorMode == ColorMode.SystemTaskbar;
            CustomColorRadio.IsChecked = _workingConfig.ColorMode == ColorMode.Custom;
            HexColorBox.Text = _workingConfig.CustomColorHex;
            AccentHexBox.Text = _workingConfig.AccentColorHex;
            UpdateColorPreview();

            OpacitySlider.Value = Math.Clamp(Math.Round((1.0 - _workingConfig.Opacity) * 100), 0, 80);
            WidthSlider.Value = Math.Clamp(_workingConfig.PanelWidth, 260, 480);
            OpenDelaySlider.Value = Math.Clamp(_workingConfig.TriggerOpenDelayMs, 0, 1000);
            HideDelaySlider.Value = Math.Clamp(_workingConfig.AutoHideDelayMs, 100, 3000);

            bool realAutoStart = AutoStartService.IsEnabled();
            _workingConfig.StartWithWindows = realAutoStart;
            AutoStartCheck.IsChecked = realAutoStart;
            EdgeIndicatorCheck.IsChecked = _workingConfig.ShowEdgeIndicator;
            SearchBarCheck.IsChecked = _workingConfig.ShowSearchBar;
            HotkeyCheck.IsChecked = _workingConfig.EnableGlobalHotkey;
            IgnoreFullscreenCheck.IsChecked = _workingConfig.IgnoreFullscreenApps;
            ShowStatusBarCheck.IsChecked = _workingConfig.ShowStatusBar;

            MonitorCombo.Items.Clear();
            var monitors = Win11Interop.GetAllMonitors();
            int selMonIdx = 0;
            for (int i = 0; i < monitors.Count; i++)
            {
                MonitorCombo.Items.Add(new ComboBoxItem { Content = monitors[i].FriendlyName, Tag = monitors[i].DeviceName });
                if (!string.IsNullOrWhiteSpace(_workingConfig.SelectedMonitorDevice) &&
                    string.Equals(monitors[i].DeviceName, _workingConfig.SelectedMonitorDevice, StringComparison.OrdinalIgnoreCase))
                {
                    selMonIdx = i;
                }
            }
            if (MonitorCombo.Items.Count > 0)
                MonitorCombo.SelectedIndex = selMonIdx;

            TriggerHeightSlider.Value = Math.Clamp(_workingConfig.TriggerHeightPercent, 20, 100);
            TriggerOffsetSlider.Value = Math.Clamp(_workingConfig.TriggerOffsetPercent, 0, 100);

            OpacityValueText.Text = $"{Math.Round(OpacitySlider.Value)}%";
            WidthValueText.Text = $"{Math.Round(WidthSlider.Value)} px";
            OpenDelayText.Text = $"{Math.Round(OpenDelaySlider.Value)} мс";
            HideDelayText.Text = $"{Math.Round(HideDelaySlider.Value)} мс";
            TriggerHeightText.Text = $"{Math.Round(TriggerHeightSlider.Value)}%";
            TriggerOffsetText.Text = $"{Math.Round(TriggerOffsetSlider.Value)}%";

            UpdateAccentVisuals();
            UpdateIconPresetButtons(_workingConfig.IconSize);

            var ver = Assembly.GetExecutingAssembly().GetName().Version;
            if (AppVersionText is not null && ver is not null)
                AppVersionText.Text = $"EdgeDock v{ver.Major}.{ver.Minor}.{ver.Build}";

            UpdateCustomColorVisibility();
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void SyncUiToWorkingConfig()
    {
        if (_isLoading || _workingConfig is null || EdgeLeftRadio is null || LayoutCombo is null ||
            CustomColorRadio is null || HexColorBox is null || AccentHexBox is null ||
            OpacitySlider is null || WidthSlider is null || OpenDelaySlider is null ||
            HideDelaySlider is null || AutoStartCheck is null || EdgeIndicatorCheck is null ||
            SearchBarCheck is null || HotkeyCheck is null || IgnoreFullscreenCheck is null)
            return;

        _workingConfig.Edge = EdgeLeftRadio.IsChecked == true ? DockEdge.Left : DockEdge.Right;

        if (LayoutCombo.SelectedItem is ComboBoxItem item &&
            Enum.TryParse<LayoutTheme>(item.Tag?.ToString(), out var layout))
        {
            _workingConfig.Layout = layout;
        }

        if (GlassStyleCombo?.SelectedItem is ComboBoxItem gi &&
            Enum.TryParse<GlassStyle>(gi.Tag?.ToString(), out var glass))
        {
            _workingConfig.GlassStyle = glass;
        }

        _workingConfig.ColorMode = CustomColorRadio.IsChecked == true
            ? ColorMode.Custom
            : ColorMode.SystemTaskbar;

        if (Win11Interop.TryParseHexColor(HexColorBox.Text, out _))
            _workingConfig.CustomColorHex = HexColorBox.Text.Trim();

        if (Win11Interop.TryParseHexColor(AccentHexBox.Text, out _))
            _workingConfig.AccentColorHex = AccentHexBox.Text.Trim();

        _workingConfig.Opacity = Math.Round(1.0 - (OpacitySlider.Value / 100.0), 2);
        _workingConfig.PanelWidth = (int)Math.Round(WidthSlider.Value);
        _workingConfig.TriggerOpenDelayMs = (int)Math.Round(OpenDelaySlider.Value);
        _workingConfig.AutoHideDelayMs = (int)Math.Round(HideDelaySlider.Value);
        _workingConfig.StartWithWindows = AutoStartCheck.IsChecked == true;
        _workingConfig.ShowEdgeIndicator = EdgeIndicatorCheck.IsChecked == true;
        _workingConfig.ShowSearchBar = SearchBarCheck.IsChecked == true;
        _workingConfig.EnableGlobalHotkey = HotkeyCheck.IsChecked == true;
        _workingConfig.IgnoreFullscreenApps = IgnoreFullscreenCheck.IsChecked == true;
        if (ShowStatusBarCheck is not null)
            _workingConfig.ShowStatusBar = ShowStatusBarCheck.IsChecked == true;
        if (TriggerHeightSlider is not null)
            _workingConfig.TriggerHeightPercent = (int)Math.Round(TriggerHeightSlider.Value);
        if (TriggerOffsetSlider is not null)
            _workingConfig.TriggerOffsetPercent = (int)Math.Round(TriggerOffsetSlider.Value);
        if (MonitorCombo?.SelectedItem is ComboBoxItem mi)
            _workingConfig.SelectedMonitorDevice = mi.Tag?.ToString() ?? string.Empty;
    }

    private void ScheduleApplyAndSave()
    {
        if (_isLoading) return;
        SyncUiToWorkingConfig();
        _hasPendingSave = true;
        _saveDebounceTimer.Stop();
        _saveDebounceTimer.Start();
    }

    private void FlushSave()
    {
        if (_workingConfig is null) return;
        _hasPendingSave = false;
        _onApplyAndSave?.Invoke(_workingConfig);
    }

    private void UpdateCustomColorVisibility()
    {
        if (CustomColorPanel is not null)
            CustomColorPanel.IsEnabled = CustomColorRadio?.IsChecked == true;
    }

    private void UpdateAccentVisuals()
    {
        var accent = Win11Interop.ParseHexColor(_workingConfig.AccentColorHex, Color.FromRgb(0x60, 0xCD, 0xFF));
        var accentBrush = new SolidColorBrush(accent);
        var contrastBrush = new SolidColorBrush(Win11Interop.GetContrastTextColor(accent));

        if (DoneBtn is not null)
        {
            DoneBtn.Background = accentBrush;
            DoneBtn.Foreground = contrastBrush;
        }
        if (OpacityValueText is not null) OpacityValueText.Foreground = accentBrush;
        if (WidthValueText is not null) WidthValueText.Foreground = accentBrush;
        if (OpenDelayText is not null) OpenDelayText.Foreground = accentBrush;
        if (HideDelayText is not null) HideDelayText.Foreground = accentBrush;
        if (TriggerHeightText is not null) TriggerHeightText.Foreground = accentBrush;
        if (TriggerOffsetText is not null) TriggerOffsetText.Foreground = accentBrush;
    }

    private void LiveControl_Changed(object sender, RoutedEventArgs e) => ScheduleApplyAndSave();

    private void ColorMode_Changed(object sender, RoutedEventArgs e)
    {
        UpdateCustomColorVisibility();
        ScheduleApplyAndSave();
    }

    private void ColorPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string hex)
        {
            CustomColorRadio.IsChecked = true;
            HexColorBox.Text = hex;
            ScheduleApplyAndSave();
        }
    }

    private void AccentPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string hex)
        {
            AccentHexBox.Text = hex;
            ScheduleApplyAndSave();
        }
    }

    private void HexColorBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateColorPreview();
        ScheduleApplyAndSave();
    }

    private void AccentHexBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (Win11Interop.TryParseHexColor(AccentHexBox.Text, out _))
        {
            _workingConfig.AccentColorHex = AccentHexBox.Text.Trim();
            UpdateAccentVisuals();
            UpdateIconPresetButtons(_workingConfig.IconSize);
        }
        ScheduleApplyAndSave();
    }

    private void UpdateColorPreview()
    {
        if (ColorPreviewBox is null || HexColorBox is null) return;
        var c = Win11Interop.ParseHexColor(HexColorBox.Text, Color.FromRgb(0x20, 0x20, 0x20));
        ColorPreviewBox.Background = new SolidColorBrush(c);
    }

    private void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpacityValueText is not null)
            OpacityValueText.Text = $"{Math.Round(e.NewValue)}%";
        ScheduleApplyAndSave();
    }

    private void IconPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && int.TryParse(btn.Tag?.ToString(), out int size))
        {
            _workingConfig.IconSize = size;
            UpdateIconPresetButtons(size);
            ScheduleApplyAndSave();
        }
    }

    private void UpdateIconPresetButtons(int size)
    {
        int snapped = size switch
        {
            <= 27 => 24,
            <= 35 => 32,
            <= 43 => 40,
            _ => 48
        };

        var accent = Win11Interop.ParseHexColor(_workingConfig.AccentColorHex, Color.FromRgb(0x60, 0xCD, 0xFF));
        var activeBg = new SolidColorBrush(accent);
        var activeFg = new SolidColorBrush(Win11Interop.GetContrastTextColor(accent));

        Button[] btns = { IconSmallBtn, IconMediumBtn, IconLargeBtn, IconXLargeBtn };
        foreach (var b in btns)
        {
            if (b is null) continue;
            bool active = int.TryParse(b.Tag?.ToString(), out int t) && t == snapped;
            b.Background = active ? activeBg : new SolidColorBrush(Color.FromRgb(0x36, 0x36, 0x3C));
            b.Foreground = active ? activeFg : Brushes.White;
            b.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private void WidthSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (WidthValueText is not null)
            WidthValueText.Text = $"{Math.Round(e.NewValue)} px";
        ScheduleApplyAndSave();
    }

    private void OpenDelaySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpenDelayText is not null)
            OpenDelayText.Text = $"{Math.Round(e.NewValue)} мс";
        ScheduleApplyAndSave();
    }

    private void HideDelaySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (HideDelayText is not null)
            HideDelayText.Text = $"{Math.Round(e.NewValue)} мс";
        ScheduleApplyAndSave();
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        SyncUiToWorkingConfig();
        var dialog = new SaveFileDialog
        {
            Title = "Экспорт настроек EdgeDock",
            Filter = "JSON (*.json)|*.json",
            FileName = "edgedock-backup.json"
        };

        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                ConfigService.ExportTo(_workingConfig, dialog.FileName);
                MessageBox.Show("Настройки успешно экспортированы.", "EdgeDock", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка экспорта: {ex.Message}", "EdgeDock", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Импорт настроек EdgeDock",
            Filter = "JSON (*.json)|*.json"
        };

        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                var imported = ConfigService.ImportFrom(dialog.FileName);
                if (imported is not null)
                {
                    _workingConfig = imported;
                    LoadValues();
                    FlushSave();
                    MessageBox.Show("Настройки успешно импортированы.", "EdgeDock", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка импорта: {ex.Message}", "EdgeDock", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void AboutLink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch { }
        e.Handled = true;
    }


    private void TriggerHeightSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TriggerHeightText is not null)
            TriggerHeightText.Text = $"{Math.Round(e.NewValue)}%";
        ScheduleApplyAndSave();
    }

    private void TriggerOffsetSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TriggerOffsetText is not null)
            TriggerOffsetText.Text = $"{Math.Round(e.NewValue)}%";
        ScheduleApplyAndSave();
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (CheckUpdatesBtn is null || UpdateStatusText is null) return;
        CheckUpdatesBtn.IsEnabled = false;
        UpdateStatusText.Text = "Проверка...";
        try
        {
            var res = await UpdateCheckerService.CheckLatestReleaseAsync();
            if (!res.Success)
            {
                UpdateStatusText.Text = "Не удалось проверить";
            }
            else if (res.HasUpdate)
            {
                UpdateStatusText.Text = $"Доступна v{res.LatestVersion}!";
                var answer = MessageBox.Show(
                    $"Найдена новая версия EdgeDock v{res.LatestVersion}.\nОткрыть страницу загрузки на GitHub?",
                    "Обновление EdgeDock",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);
                if (answer == MessageBoxResult.Yes)
                {
                    Process.Start(new ProcessStartInfo(res.ReleaseUrl) { UseShellExecute = true });
                }
            }
            else
            {
                UpdateStatusText.Text = "Установлена последняя версия";
            }
        }
        finally
        {
            CheckUpdatesBtn.IsEnabled = true;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
