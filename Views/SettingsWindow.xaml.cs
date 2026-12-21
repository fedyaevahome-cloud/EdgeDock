using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EdgeDock.Models;
using EdgeDock.Services;
using Microsoft.Win32;

namespace EdgeDock.Views;

public partial class SettingsWindow : Window
{
    private AppConfig _workingConfig;
    private readonly Action<AppConfig> _onLivePreview;
    private readonly Action<AppConfig> _onSave;
    private readonly Action _onCancel;
    private readonly Action _onExitApp;
    private bool _isLoading = true;
    private bool _saved;

    public SettingsWindow(
        AppConfig currentConfig,
        Action<AppConfig> onLivePreview,
        Action<AppConfig> onSave,
        Action onCancel,
        Action onExitApp)
    {
        _isLoading = true;
        _workingConfig = currentConfig;
        _onLivePreview = onLivePreview;
        _onSave = onSave;
        _onCancel = onCancel;
        _onExitApp = onExitApp;

        InitializeComponent();

        SourceInitialized += (_, _) => Win11Interop.ApplyWindows11Style(this, isDark: true, useAcrylic: false);
        Closed += (_, _) =>
        {
            if (!_saved)
                _onCancel?.Invoke();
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
            IconSizeSlider.Value = Math.Clamp(_workingConfig.IconSize, 16, 64);
            WidthSlider.Value = Math.Clamp(_workingConfig.PanelWidth, 260, 480);
            HideDelaySlider.Value = Math.Clamp(_workingConfig.AutoHideDelayMs, 100, 3000);

            AutoStartCheck.IsChecked = AutoStartService.IsEnabled() || _workingConfig.StartWithWindows;
            EdgeIndicatorCheck.IsChecked = _workingConfig.ShowEdgeIndicator;
            SearchBarCheck.IsChecked = _workingConfig.ShowSearchBar;
            HotkeyCheck.IsChecked = _workingConfig.EnableGlobalHotkey;

            OpacityValueText.Text = $"{Math.Round(OpacitySlider.Value)}%";
            IconSizeValueText.Text = $"{Math.Round(IconSizeSlider.Value)} px";
            WidthValueText.Text = $"{Math.Round(WidthSlider.Value)} px";
            HideDelayText.Text = $"{Math.Round(HideDelaySlider.Value)} мс";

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
            OpacitySlider is null || IconSizeSlider is null || WidthSlider is null ||
            HideDelaySlider is null || AutoStartCheck is null || EdgeIndicatorCheck is null ||
            SearchBarCheck is null || HotkeyCheck is null)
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

        _workingConfig.CustomColorHex = string.IsNullOrWhiteSpace(HexColorBox.Text)
            ? "#202020"
            : HexColorBox.Text.Trim();

        _workingConfig.AccentColorHex = string.IsNullOrWhiteSpace(AccentHexBox.Text)
            ? "#60CDFF"
            : AccentHexBox.Text.Trim();

        _workingConfig.Opacity = Math.Round(1.0 - (OpacitySlider.Value / 100.0), 2);
        _workingConfig.IconSize = (int)Math.Round(IconSizeSlider.Value);
        _workingConfig.PanelWidth = (int)Math.Round(WidthSlider.Value);
        _workingConfig.AutoHideDelayMs = (int)Math.Round(HideDelaySlider.Value);
        _workingConfig.StartWithWindows = AutoStartCheck.IsChecked == true;
        _workingConfig.ShowEdgeIndicator = EdgeIndicatorCheck.IsChecked == true;
        _workingConfig.ShowSearchBar = SearchBarCheck.IsChecked == true;
        _workingConfig.EnableGlobalHotkey = HotkeyCheck.IsChecked == true;
    }

    private void PushLivePreview()
    {
        if (_isLoading) return;
        SyncUiToWorkingConfig();
        _onLivePreview?.Invoke(_workingConfig);
    }

    private void UpdateCustomColorVisibility()
    {
        if (CustomColorPanel is not null)
            CustomColorPanel.IsEnabled = CustomColorRadio?.IsChecked == true;
    }

    private void LiveControl_Changed(object sender, RoutedEventArgs e) => PushLivePreview();

    private void ColorMode_Changed(object sender, RoutedEventArgs e)
    {
        UpdateCustomColorVisibility();
        PushLivePreview();
    }

    private void ColorPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string hex)
        {
            CustomColorRadio.IsChecked = true;
            HexColorBox.Text = hex;
            PushLivePreview();
        }
    }

    private void AccentPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string hex)
        {
            AccentHexBox.Text = hex;
            PushLivePreview();
        }
    }

    private void HexColorBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateColorPreview();
        PushLivePreview();
    }

    private void AccentHexBox_TextChanged(object sender, TextChangedEventArgs e) => PushLivePreview();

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
        PushLivePreview();
    }

    private void IconSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IconSizeValueText is not null)
            IconSizeValueText.Text = $"{Math.Round(e.NewValue)} px";
        PushLivePreview();
    }

    private void WidthSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (WidthValueText is not null)
            WidthValueText.Text = $"{Math.Round(e.NewValue)} px";
        PushLivePreview();
    }

    private void HideDelaySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (HideDelayText is not null)
            HideDelayText.Text = $"{Math.Round(e.NewValue)} мс";
        PushLivePreview();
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
                    _onLivePreview?.Invoke(_workingConfig);
                    MessageBox.Show("Настройки успешно импортированы.", "EdgeDock", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка импорта: {ex.Message}", "EdgeDock", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        SyncUiToWorkingConfig();
        _saved = true;
        _onSave?.Invoke(_workingConfig);
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _saved = false;
        Close();
    }

    private void ExitApp_Click(object sender, RoutedEventArgs e)
    {
        _saved = true;
        Close();
        _onExitApp?.Invoke();
    }
}
