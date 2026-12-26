using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using EdgeDock.Models;
using EdgeDock.Services;

namespace EdgeDock.Views;

public partial class EdgeTriggerWindow : Window
{
    private AppConfig _config;
    private readonly Action _onTrigger;
    private readonly DispatcherTimer _openDelayTimer;
    private readonly DispatcherTimer _fullscreenTimer;
    private bool _allowClose;
    private bool _isPreviewMode;
    private bool _isHiddenByFullscreen;
    private bool _shouldBeVisible = true;

    public EdgeTriggerWindow(AppConfig config, Action onTrigger)
    {
        InitializeComponent();
        _config = config;
        _onTrigger = onTrigger;

        _openDelayTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(Math.Clamp(_config.TriggerOpenDelayMs, 0, 1000))
        };
        _openDelayTimer.Tick += (_, _) =>
        {
            _openDelayTimer.Stop();
            if (_config.IgnoreFullscreenApps && Win11Interop.IsFullscreenAppActive())
                return;
            _onTrigger();
        };

        _fullscreenTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(900)
        };
        _fullscreenTimer.Tick += (_, _) => SyncFullscreenVisibility();

        SourceInitialized += (_, _) => Win11Interop.HideFromAltTab(this, noActivate: true);
        MouseLeave += (_, _) => _openDelayTimer.Stop();
        Closing += (_, e) =>
        {
            if (!_allowClose) e.Cancel = true;
        };
    }

    private void UpdateFullscreenTimerState()
    {
        if (_config.IgnoreFullscreenApps && !_isPreviewMode)
        {
            if (!_fullscreenTimer.IsEnabled)
                _fullscreenTimer.Start();
            SyncFullscreenVisibility();
        }
        else
        {
            if (_fullscreenTimer.IsEnabled)
                _fullscreenTimer.Stop();
            if (_isHiddenByFullscreen)
            {
                _isHiddenByFullscreen = false;
                Topmost = true;
                if (_shouldBeVisible && !IsVisible)
                    Show();
            }
        }
    }

    private void SyncFullscreenVisibility()
    {
        if (_isPreviewMode || !_config.IgnoreFullscreenApps) return;

        bool fs = Win11Interop.IsFullscreenAppActive();
        if (fs && !_isHiddenByFullscreen)
        {
            _isHiddenByFullscreen = true;
            _openDelayTimer.Stop();
            Topmost = false;
            if (IsVisible) Hide();
        }
        else if (!fs && _isHiddenByFullscreen)
        {
            _isHiddenByFullscreen = false;
            Topmost = true;
            if (_shouldBeVisible)
            {
                UpdatePosition();
                if (!IsVisible) Show();
            }
        }
    }

    public void UpdateConfig(AppConfig config)
    {
        _config = config;
        _openDelayTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_config.TriggerOpenDelayMs, 0, 1000));
        UpdatePosition();
        UpdateFullscreenTimerState();
    }

    public void UpdatePosition()
    {
        var workArea = Win11Interop.GetMonitorWorkArea(_config.SelectedMonitorDevice);
        Width = Math.Max(6, Math.Clamp(_config.TriggerWidthPx, 2, 16));

        double heightFraction = Math.Clamp(_config.TriggerHeightPercent, 20, 100) / 100.0;
        Height = Math.Max(100, workArea.Height * heightFraction);

        double freeY = Math.Max(0, workArea.Height - Height);
        double offsetFraction = Math.Clamp(_config.TriggerOffsetPercent, 0, 100) / 100.0;
        Top = workArea.Top + freeY * offsetFraction;
        Left = _config.Edge == DockEdge.Left ? workArea.Left : workArea.Right - Width;

        PillIndicator.Visibility = _config.ShowEdgeIndicator ? Visibility.Visible : Visibility.Collapsed;
        PillIndicator.HorizontalAlignment = _config.Edge == DockEdge.Left
            ? HorizontalAlignment.Left
            : HorizontalAlignment.Right;

        var accent = Win11Interop.ParseHexColor(_config.AccentColorHex, Color.FromRgb(0x60, 0xCD, 0xFF));
        byte alpha = _isPreviewMode ? (byte)0xCC : (byte)0x55;
        PillIndicator.Background = new SolidColorBrush(Color.FromArgb(alpha, accent.R, accent.G, accent.B));
    }

    public void SetPreviewMode(bool active)
    {
        _isPreviewMode = active;
        if (active)
        {
            _isHiddenByFullscreen = false;
            Topmost = true;
            UpdatePosition();
            if (!IsVisible) Show();
        }
        else
        {
            UpdatePosition();
        }
        UpdateFullscreenTimerState();
    }

    public void SetTriggerVisible(bool visible)
    {
        _shouldBeVisible = visible;
        if (visible || _isPreviewMode)
        {
            UpdatePosition();
            if (!_isHiddenByFullscreen && !IsVisible) Show();
        }
        else
        {
            _openDelayTimer.Stop();
            if (IsVisible) Hide();
        }
        UpdateFullscreenTimerState();
    }

    private void Window_MouseEnter(object sender, MouseEventArgs e)
    {
        if (_isPreviewMode) return;
        if (_config.IgnoreFullscreenApps && Win11Interop.IsFullscreenAppActive())
            return;

        if (_config.TriggerOpenDelayMs <= 0)
        {
            _onTrigger();
        }
        else
        {
            _openDelayTimer.Stop();
            _openDelayTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_config.TriggerOpenDelayMs, 0, 1000));
            _openDelayTimer.Start();
        }
    }

    private void Window_DragEnter(object sender, DragEventArgs e)
    {
        _openDelayTimer.Stop();
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            if (!(_config.IgnoreFullscreenApps && Win11Interop.IsFullscreenAppActive()))
                _onTrigger();
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    public void ShutdownCleanly()
    {
        _openDelayTimer.Stop();
        _fullscreenTimer.Stop();
        _allowClose = true;
        Close();
    }
}
