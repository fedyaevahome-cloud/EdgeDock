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
    private bool _allowClose;
    private bool _isPreviewMode;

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

        SourceInitialized += (_, _) => Win11Interop.HideFromAltTab(this, noActivate: true);
        MouseLeave += (_, _) => _openDelayTimer.Stop();
        Closing += (_, e) =>
        {
            if (!_allowClose) e.Cancel = true;
        };
    }

    public void UpdateConfig(AppConfig config)
    {
        _config = config;
        _openDelayTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_config.TriggerOpenDelayMs, 0, 1000));
        UpdatePosition();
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
        PillIndicator.Background = new SolidColorBrush(Color.FromArgb(0xCC, accent.R, accent.G, accent.B));
    }

    public void SetPreviewMode(bool active)
    {
        _isPreviewMode = active;
        if (active)
        {
            UpdatePosition();
            if (!IsVisible) Show();
        }
    }

    public void SetTriggerVisible(bool visible)
    {
        if (visible || _isPreviewMode)
        {
            UpdatePosition();
            if (!IsVisible) Show();
        }
        else
        {
            _openDelayTimer.Stop();
            if (IsVisible) Hide();
        }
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
        _allowClose = true;
        Close();
    }
}
