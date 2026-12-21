using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using EdgeDock.Models;
using EdgeDock.Services;

namespace EdgeDock.Views;

public partial class EdgeTriggerWindow : Window
{
    private AppConfig _config;
    private readonly Action _onTrigger;
    private bool _allowClose;

    public EdgeTriggerWindow(AppConfig config, Action onTrigger)
    {
        InitializeComponent();
        _config = config;
        _onTrigger = onTrigger;

        SourceInitialized += (_, _) => Win11Interop.HideFromAltTab(this, noActivate: true);
        Closing += (_, e) =>
        {
            if (!_allowClose) e.Cancel = true;
        };
    }

    public void UpdateConfig(AppConfig config)
    {
        _config = config;
        UpdatePosition();
    }

    public void UpdatePosition()
    {
        var workArea = SystemParameters.WorkArea;
        Width = Math.Max(6, Math.Clamp(_config.TriggerWidthPx, 2, 16));
        Height = Math.Max(140, workArea.Height * 0.65);
        Top = workArea.Top + (workArea.Height - Height) / 2.0;
        Left = _config.Edge == DockEdge.Left ? workArea.Left : workArea.Right - Width;

        PillIndicator.Visibility = _config.ShowEdgeIndicator ? Visibility.Visible : Visibility.Collapsed;
        PillIndicator.HorizontalAlignment = _config.Edge == DockEdge.Left
            ? HorizontalAlignment.Left
            : HorizontalAlignment.Right;

        var accent = Win11Interop.ParseHexColor(_config.AccentColorHex, Color.FromRgb(0x60, 0xCD, 0xFF));
        PillIndicator.Background = new SolidColorBrush(Color.FromArgb(0xB8, accent.R, accent.G, accent.B));
    }

    public void SetTriggerVisible(bool visible)
    {
        if (visible)
        {
            UpdatePosition();
            if (!IsVisible) Show();
        }
        else
        {
            if (IsVisible) Hide();
        }
    }

    private void Window_MouseEnter(object sender, MouseEventArgs e)
    {
        if (Win11Interop.IsFullscreenAppActive())
            return;

        _onTrigger();
    }

    private void Window_DragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            if (!Win11Interop.IsFullscreenAppActive())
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
        _allowClose = true;
        Close();
    }
}
