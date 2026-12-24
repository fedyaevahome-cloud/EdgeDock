using System.Diagnostics;
using System.Reflection;
using System.Threading;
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
    private UpdateCheckResult? _availableUpdate;
    private CancellationTokenSource? _updateCts;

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
            _updateCts?.Cancel();
            _updateCts?.Dispose();
            _updateCts = null;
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

            if (LanguageCombo is not null)
            {
                for (int i = 0; i < LanguageCombo.Items.Count; i++)
                {
                    if (LanguageCombo.Items[i] is ComboBoxItem li &&
                        string.Equals(li.Tag?.ToString(), _workingConfig.Language.ToString(), StringComparison.OrdinalIgnoreCase))
                    {
                        LanguageCombo.SelectedIndex = i;
                        break;
                    }
                }
            }
            LocalizationService.Apply(_workingConfig.Language);
            ApplyLocalization();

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
            ShowDrivesCheck.IsChecked = _workingConfig.ShowDrivesSection;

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

            string msUnit = LocalizationService.T("мс", "ms");
            OpacityValueText.Text = $"{Math.Round(OpacitySlider.Value)}%";
            WidthValueText.Text = $"{Math.Round(WidthSlider.Value)} px";
            OpenDelayText.Text = $"{Math.Round(OpenDelaySlider.Value)} {msUnit}";
            HideDelayText.Text = $"{Math.Round(HideDelaySlider.Value)} {msUnit}";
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
        if (ShowDrivesCheck is not null)
            _workingConfig.ShowDrivesSection = ShowDrivesCheck.IsChecked == true;
        if (TriggerHeightSlider is not null)
            _workingConfig.TriggerHeightPercent = (int)Math.Round(TriggerHeightSlider.Value);
        if (TriggerOffsetSlider is not null)
            _workingConfig.TriggerOffsetPercent = (int)Math.Round(TriggerOffsetSlider.Value);
        if (MonitorCombo?.SelectedItem is ComboBoxItem mi)
            _workingConfig.SelectedMonitorDevice = mi.Tag?.ToString() ?? string.Empty;
        if (LanguageCombo?.SelectedItem is ComboBoxItem li &&
            Enum.TryParse<AppLanguage>(li.Tag?.ToString(), out var lang))
        {
            _workingConfig.Language = lang;
        }
    }

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || LanguageCombo?.SelectedItem is not ComboBoxItem li) return;
        if (Enum.TryParse<AppLanguage>(li.Tag?.ToString(), out var lang))
        {
            _workingConfig.Language = lang;
            LocalizationService.Apply(lang);
            ApplyLocalization();
            RefreshMonitorNames();
            ScheduleApplyAndSave();
        }
    }

    private void RefreshMonitorNames()
    {
        if (MonitorCombo is null) return;
        bool prevLoading = _isLoading;
        _isLoading = true;
        try
        {
            string selectedDev = _workingConfig.SelectedMonitorDevice ?? string.Empty;
            MonitorCombo.Items.Clear();
            var monitors = Win11Interop.GetAllMonitors();
            int selIdx = 0;
            for (int i = 0; i < monitors.Count; i++)
            {
                MonitorCombo.Items.Add(new ComboBoxItem { Content = monitors[i].FriendlyName, Tag = monitors[i].DeviceName });
                if (!string.IsNullOrWhiteSpace(selectedDev) &&
                    string.Equals(monitors[i].DeviceName, selectedDev, StringComparison.OrdinalIgnoreCase))
                {
                    selIdx = i;
                }
            }
            if (MonitorCombo.Items.Count > 0)
                MonitorCombo.SelectedIndex = selIdx;
        }
        finally
        {
            _isLoading = prevLoading;
        }
    }

    private void ApplyLocalization()
    {
        Title = LocalizationService.T("Настройки EdgeDock", "EdgeDock Settings");
        WindowHeaderTitle.Text = LocalizationService.T("Настройки EdgeDock", "EdgeDock Settings");
        WindowHeaderSubtitle.Text = LocalizationService.T(
            "Все изменения применяются и сохраняются автоматически",
            "All changes are applied and saved automatically");

        AppearanceTab.Header = LocalizationService.T("Внешний вид", "Appearance");
        BehaviorTab.Header = LocalizationService.T("Поведение", "Behavior");
        SystemTab.Header = LocalizationService.T("Система", "System");

        LayoutLabel.Text = LocalizationService.T("Тема расположения ярлыков", "Shortcut layout");
        LayoutGridItem.Content = LocalizationService.T("Сетка", "Grid");
        LayoutListItem.Content = LocalizationService.T("Список", "List");
        LayoutCompactItem.Content = LocalizationService.T("Компактный (только иконки)", "Compact (icons only)");
        LayoutTilesItem.Content = LocalizationService.T("Плитки Windows 11", "Windows 11 Tiles");

        GlassStyleLabel.Text = LocalizationService.T("Эффект стекла", "Glass effect");
        GlassFrostedItem.Content = LocalizationService.T("Матовое стекло (Frosted Blur)", "Frosted Blur");
        GlassAcrylicItem.Content = LocalizationService.T("Акрил Windows 11 (Acrylic)", "Windows 11 Acrylic");
        GlassMicaItem.Content = LocalizationService.T("Mica Windows 11", "Windows 11 Mica");
        GlassSimpleItem.Content = LocalizationService.T("Простая прозрачность", "Simple Transparency");

        OpacityLabel.Text = LocalizationService.T("Прозрачность панели", "Panel transparency");
        IconSizeLabel.Text = LocalizationService.T("Размер иконок", "Icon size");
        IconSmallBtn.Content = LocalizationService.T("Малые", "Small");
        IconMediumBtn.Content = LocalizationService.T("Средние", "Medium");
        IconLargeBtn.Content = LocalizationService.T("Крупные", "Large");
        IconXLargeBtn.Content = LocalizationService.T("Оч. крупные", "XL");
        PanelWidthLabel.Text = LocalizationService.T("Ширина панели", "Panel width");

        PanelColorLabel.Text = LocalizationService.T("Цвет панели", "Panel color");
        TaskbarColorRadio.Content = LocalizationService.T("Как нижняя панель задач Windows", "Match Windows taskbar");
        CustomColorRadio.Content = LocalizationService.T("Пользовательский цвет", "Custom color");
        AccentColorLabel.Text = LocalizationService.T("Акцентный цвет (иконки, индикатор края)", "Accent color (icons, edge indicator)");

        PositionLabel.Text = LocalizationService.T("Расположение панели", "Panel edge");
        EdgeLeftRadio.Content = LocalizationService.T("Слева", "Left");
        EdgeRightRadio.Content = LocalizationService.T("Справа", "Right");
        MonitorLabel.Text = LocalizationService.T("Монитор", "Monitor");

        OpenDelayLabel.Text = LocalizationService.T("Задержка перед открытием", "Open delay");
        HideDelayLabel.Text = LocalizationService.T("Задержка перед скрытием", "Auto-hide delay");
        TriggerHeightLabel.Text = LocalizationService.T("Высота полоски у края", "Edge strip height");
        TriggerOffsetLabel.Text = LocalizationService.T("Смещение полоски по вертикали", "Edge strip vertical offset");

        string msUnit = LocalizationService.T("мс", "ms");
        if (OpenDelayText is not null && OpenDelaySlider is not null)
            OpenDelayText.Text = $"{Math.Round(OpenDelaySlider.Value)} {msUnit}";
        if (HideDelayText is not null && HideDelaySlider is not null)
            HideDelayText.Text = $"{Math.Round(HideDelaySlider.Value)} {msUnit}";

        EdgeIndicatorCheck.Content = LocalizationService.T("Показывать полоску-подсказку у края экрана", "Show edge indicator strip");
        SearchBarCheck.Content = LocalizationService.T("Показывать строку быстрого поиска в панели", "Show quick search bar");
        HotkeyCheck.Content = LocalizationService.T("Открывать / скрывать панель по Ctrl + Alt + D", "Toggle panel with Ctrl + Alt + D");
        IgnoreFullscreenCheck.Content = LocalizationService.T("Не открывать поверх игр и полноэкранного видео", "Hide behind games and fullscreen video");
        ShowStatusBarCheck.Content = LocalizationService.T("Показывать мини-статус CPU / RAM внизу панели", "Show CPU / RAM mini status bar");
        ShowDrivesCheck.Content = LocalizationService.T("Показывать примонтированные диски и USB", "Show mounted drives and USB");

        LanguageLabel.Text = LocalizationService.T("Язык интерфейса", "Interface language");
        LangSystemItem.Content = LocalizationService.T("Как в системе", "System default");
        AutoStartCheck.Content = LocalizationService.T("Запускать EdgeDock вместе с Windows", "Start EdgeDock with Windows");

        BackupTitleText.Text = LocalizationService.T("Резервная копия", "Backup");
        BackupHintText.Text = LocalizationService.T(
            "Локальная копия config.json.bak создаётся автоматически перед каждым сохранением.",
            "A local config.json.bak copy is created automatically before every save.");
        ExportBtn.Content = LocalizationService.T("Экспорт настроек...", "Export settings...");
        ImportBtn.Content = LocalizationService.T("Импорт настроек...", "Import settings...");

        AboutTitleText.Text = LocalizationService.T("О программе", "About");
        DeveloperRun.Text = LocalizationService.T("Разработчик: ", "Developer: ");
        LicenseRun.Text = LocalizationService.T("Лицензия: ", "License: ");
        SupportRun.Text = LocalizationService.T("♥ Поддержать проект", "♥ Support project");
        CheckUpdatesBtn.Content = LocalizationService.T("Проверить обновления", "Check for updates");
        if (CancelUpdateBtn is not null)
            CancelUpdateBtn.Content = LocalizationService.T("Отмена", "Cancel");
        if (InstallUpdateBtn is not null && _availableUpdate is not null)
            InstallUpdateBtn.Content = LocalizationService.T(
                $"Скачать и установить v{_availableUpdate.LatestVersion}",
                $"Download & Install v{_availableUpdate.LatestVersion}");

        TrayExitHintText.Text = LocalizationService.T(
            "Выход из EdgeDock доступен через меню в трее",
            "Exit EdgeDock from the system tray menu");
        DoneBtn.Content = LocalizationService.T("Готово", "Done");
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
        if (InstallUpdateBtn is not null)
        {
            InstallUpdateBtn.Background = accentBrush;
            InstallUpdateBtn.Foreground = contrastBrush;
        }
        if (UpdateProgressFill is not null)
            UpdateProgressFill.Background = accentBrush;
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
            OpenDelayText.Text = $"{Math.Round(e.NewValue)} {LocalizationService.T("мс", "ms")}";
        ScheduleApplyAndSave();
    }

    private void HideDelaySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (HideDelayText is not null)
            HideDelayText.Text = $"{Math.Round(e.NewValue)} {LocalizationService.T("мс", "ms")}";
        ScheduleApplyAndSave();
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        SyncUiToWorkingConfig();
        var dialog = new SaveFileDialog
        {
            Title = LocalizationService.T("Экспорт настроек EdgeDock", "Export EdgeDock Settings"),
            Filter = "JSON (*.json)|*.json",
            FileName = "edgedock-backup.json"
        };

        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                ConfigService.ExportTo(_workingConfig, dialog.FileName);
                MessageBox.Show(LocalizationService.T("Настройки успешно экспортированы.", "Settings exported successfully."), "EdgeDock", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(LocalizationService.T($"Ошибка экспорта: {ex.Message}", $"Export error: {ex.Message}"), "EdgeDock", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = LocalizationService.T("Импорт настроек EdgeDock", "Import EdgeDock Settings"),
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
                    MessageBox.Show(LocalizationService.T("Настройки успешно импортированы.", "Settings imported successfully."), "EdgeDock", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(LocalizationService.T($"Ошибка импорта: {ex.Message}", $"Import error: {ex.Message}"), "EdgeDock", MessageBoxButton.OK, MessageBoxImage.Error);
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
        if (InstallUpdateBtn is not null) InstallUpdateBtn.Visibility = Visibility.Collapsed;
        if (UpdateProgressTrack is not null) UpdateProgressTrack.Visibility = Visibility.Collapsed;
        _availableUpdate = null;
        UpdateStatusText.Text = LocalizationService.T("Проверка...", "Checking...");
        try
        {
            var res = await UpdateCheckerService.CheckLatestReleaseAsync();
            if (!res.Success)
            {
                UpdateStatusText.Text = LocalizationService.T("Не удалось проверить обновления", "Could not check for updates");
            }
            else if (res.HasUpdate)
            {
                _availableUpdate = res;
                if (!string.IsNullOrWhiteSpace(res.DownloadUrl))
                {
                    string sizeHint = res.AssetSizeBytes > 0
                        ? $" ({res.AssetSizeBytes / (1024.0 * 1024.0):F1} {LocalizationService.T("МБ", "MB")})"
                        : string.Empty;
                    UpdateStatusText.Text = LocalizationService.T(
                        $"Доступна новая версия v{res.LatestVersion}{sizeHint}.",
                        $"New version v{res.LatestVersion}{sizeHint} is available.");
                    if (InstallUpdateBtn is not null)
                    {
                        InstallUpdateBtn.Content = LocalizationService.T(
                            $"Скачать и установить v{res.LatestVersion}",
                            $"Download & Install v{res.LatestVersion}");
                        InstallUpdateBtn.Visibility = Visibility.Visible;
                    }
                }
                else
                {
                    UpdateStatusText.Text = LocalizationService.T(
                        $"Доступна v{res.LatestVersion} (нет файла установщика в релизе).",
                        $"v{res.LatestVersion} is available (no installer asset in release).");
                    var answer = MessageBox.Show(
                        LocalizationService.T(
                            $"Найдена новая версия EdgeDock v{res.LatestVersion}.\nВ релизе не найден установщик .exe. Открыть страницу загрузки на GitHub?",
                            $"EdgeDock v{res.LatestVersion} is available.\nNo .exe installer asset was found in the release. Open GitHub Releases?"),
                        LocalizationService.T("Обновление EdgeDock", "EdgeDock Update"),
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Information);
                    if (answer == MessageBoxResult.Yes)
                    {
                        Process.Start(new ProcessStartInfo(res.ReleaseUrl) { UseShellExecute = true });
                    }
                }
            }
            else
            {
                UpdateStatusText.Text = LocalizationService.T("Установлена последняя версия", "Up to date");
            }
        }
        finally
        {
            CheckUpdatesBtn.IsEnabled = true;
        }
    }

    private async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate is null || string.IsNullOrWhiteSpace(_availableUpdate.DownloadUrl))
            return;

        _updateCts?.Cancel();
        _updateCts?.Dispose();
        _updateCts = new CancellationTokenSource();

        if (CheckUpdatesBtn is not null) CheckUpdatesBtn.IsEnabled = false;
        if (InstallUpdateBtn is not null) InstallUpdateBtn.Visibility = Visibility.Collapsed;
        if (CancelUpdateBtn is not null) CancelUpdateBtn.Visibility = Visibility.Visible;
        if (UpdateProgressTrack is not null) UpdateProgressTrack.Visibility = Visibility.Visible;
        if (UpdateProgressFill is not null) UpdateProgressFill.Width = 0;

        string mbUnit = LocalizationService.T("МБ", "MB");
        UpdateStatusText.Text = LocalizationService.T("Подготовка загрузки...", "Preparing download...");

        var progress = new Progress<UpdateDownloadProgress>(p =>
        {
            if (UpdateProgressTrack is null || UpdateProgressFill is null || UpdateStatusText is null)
                return;

            double trackW = UpdateProgressTrack.ActualWidth > 0 ? UpdateProgressTrack.ActualWidth : 340;
            UpdateProgressFill.Width = trackW * (Math.Clamp(p.Percent, 0, 100) / 100.0);

            double gotMb = p.BytesReceived / (1024.0 * 1024.0);
            if (p.TotalBytes > 0)
            {
                double totalMb = p.TotalBytes / (1024.0 * 1024.0);
                UpdateStatusText.Text = LocalizationService.T(
                    $"Загрузка: {p.Percent}% ({gotMb:F1} / {totalMb:F1} {mbUnit})",
                    $"Downloading: {p.Percent}% ({gotMb:F1} / {totalMb:F1} {mbUnit})");
            }
            else
            {
                UpdateStatusText.Text = LocalizationService.T(
                    $"Загрузка: {gotMb:F1} {mbUnit}...",
                    $"Downloading: {gotMb:F1} {mbUnit}...");
            }
        });

        try
        {
            string installerPath = await UpdateCheckerService.DownloadInstallerAsync(
                _availableUpdate.DownloadUrl,
                _availableUpdate.AssetName,
                _availableUpdate.AssetSizeBytes,
                progress,
                _updateCts.Token);

            if (CancelUpdateBtn is not null) CancelUpdateBtn.Visibility = Visibility.Collapsed;
            UpdateStatusText.Text = LocalizationService.T(
                "Запуск установщика и перезапуск EdgeDock...",
                "Launching installer and restarting EdgeDock...");

            await System.Threading.Tasks.Task.Delay(350);

            bool started = UpdateCheckerService.LaunchInstallerSilently(installerPath);
            if (started)
            {
                _onExitApp?.Invoke();
            }
            else
            {
                UpdateStatusText.Text = LocalizationService.T(
                    "Не удалось запустить установщик.",
                    "Failed to launch the installer.");
                if (InstallUpdateBtn is not null) InstallUpdateBtn.Visibility = Visibility.Visible;
            }
        }
        catch (OperationCanceledException)
        {
            if (UpdateProgressTrack is not null) UpdateProgressTrack.Visibility = Visibility.Collapsed;
            if (InstallUpdateBtn is not null) InstallUpdateBtn.Visibility = Visibility.Visible;
            UpdateStatusText.Text = LocalizationService.T("Загрузка отменена.", "Download canceled.");
        }
        catch (Exception ex)
        {
            if (UpdateProgressTrack is not null) UpdateProgressTrack.Visibility = Visibility.Collapsed;
            if (InstallUpdateBtn is not null) InstallUpdateBtn.Visibility = Visibility.Visible;
            UpdateStatusText.Text = LocalizationService.T(
                $"Ошибка загрузки: {ex.Message}",
                $"Download error: {ex.Message}");
        }
        finally
        {
            if (CancelUpdateBtn is not null) CancelUpdateBtn.Visibility = Visibility.Collapsed;
            if (CheckUpdatesBtn is not null) CheckUpdatesBtn.IsEnabled = true;
            _updateCts?.Dispose();
            _updateCts = null;
        }
    }

    private void CancelUpdate_Click(object sender, RoutedEventArgs e)
    {
        _updateCts?.Cancel();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
