using System.Data;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using EdgeDock.Models;
using EdgeDock.Services;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace EdgeDock.Views;

public partial class DockPanelWindow : Window
{
    private AppConfig _config;
    private readonly Action _openSettings;
    private readonly Action _exitApp;
    private readonly DispatcherTimer _hideTimer;
    private readonly DispatcherTimer _watcherDebounceTimer;
    private readonly List<FileSystemWatcher> _watchers = new();
    private HwndSource? _hwndSource;
    private readonly DispatcherTimer _themeChangeDebounceTimer;
    private readonly DispatcherTimer _fullscreenMonitorTimer;
    private readonly DispatcherTimer _autoHideWatchdogTimer;
    private readonly DispatcherTimer _statusTimer;
    private Action? _spotlightPrimaryAction;
    private const int WM_SETTINGCHANGE = 0x001A;
    private const int WM_THEMECHANGED = 0x031A;
    private const int WM_DWMCOLORIZATIONCOLORCHANGED = 0x0320;
    private const int WM_DEVICECHANGE = 0x0219;
    private bool _drivesExpanded = true;

    private bool _allowClose;
    private bool _isDialogOpen;
    private bool _isSettingsPreviewActive;
    private bool _isDraggingOver;
    private bool _isDark = true;
    private Color _currentBaseColor = Color.FromRgb(0x20, 0x20, 0x20);
    private Color _accentColor = Color.FromRgb(0x60, 0xCD, 0xFF);
    private Brush _accentBrush = new SolidColorBrush(Color.FromRgb(0x60, 0xCD, 0xFF));
    private Brush _primaryText = Brushes.White;
    private Brush _secondaryText = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF));
    private Brush _cardHover = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
    private Brush _groupBg = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
    private string _searchQuery = string.Empty;
    private const string InternalDragFormat = "EdgeDockShortcutMove";
    private const string InternalGroupDragFormat = "EdgeDockGroupMove";
    private Point _dragStartPoint;
    private Point _groupDragStartPoint;
    private ShortcutItem? _draggedItem;
    private ShortcutGroup? _draggedFromGroup;
    private ShortcutGroup? _draggedGroup;
    private string? _pendingRenameGroupId;

    public event Action? PanelShown;
    public event Action? PanelHidden;

    public DockPanelWindow(AppConfig config, Action openSettings, Action exitApp)
    {
        InitializeComponent();
        _config = config;
        _config.EnsureProfiles();
        _openSettings = openSettings;
        _exitApp = exitApp;

        _hideTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(Math.Clamp(_config.AutoHideDelayMs, 100, 3000))
        };
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            if (_isDraggingOver && !Win11Interop.IsLeftMouseButtonDown())
                _isDraggingOver = false;

            if (!_isDialogOpen && !_isSettingsPreviewActive && !_isDraggingOver && !_config.IsPinned &&
                !Win11Interop.IsCursorInsideWindow(this))
            {
                HidePanel();
            }
        };

        _watcherDebounceTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(350)
        };
        _watcherDebounceTimer.Tick += (_, _) =>
        {
            _watcherDebounceTimer.Stop();
            RebuildGroups();
        };

        _themeChangeDebounceTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _themeChangeDebounceTimer.Tick += (_, _) =>
        {
            _themeChangeDebounceTimer.Stop();
            if (_config.ColorMode == ColorMode.SystemTaskbar)
                ApplyConfig(_config);
        };

        _fullscreenMonitorTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1200)
        };
        _fullscreenMonitorTimer.Tick += (_, _) => UpdateTopmostState();

        // Лёгкий сторожевой таймер (работает только пока панель видна и не закреплена):
        // предотвращает «зависание» панели, если WPF пропустил MouseLeave или DragLeave.
        _autoHideWatchdogTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _autoHideWatchdogTimer.Tick += (_, _) =>
        {
            if (!IsVisible || _config.IsPinned || _isSettingsPreviewActive || _isHiding)
            {
                _autoHideWatchdogTimer.Stop();
                return;
            }

            if (_isDraggingOver && !Win11Interop.IsLeftMouseButtonDown())
                _isDraggingOver = false;

            if (_isDialogOpen || _isDraggingOver)
            {
                _hideTimer.Stop();
                return;
            }

            if (Win11Interop.IsCursorInsideWindow(this))
            {
                _hideTimer.Stop();
            }
            else if (!_hideTimer.IsEnabled)
            {
                _hideTimer.Start();
            }
        };

        _statusTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(2000)
        };
        _statusTimer.Tick += (_, _) => RefreshStatusBar();

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        SourceInitialized += (_, _) =>
        {
            Win11Interop.HideFromAltTab(this);
            Win11Interop.ApplyGlassBackdrop(this, _config.GlassStyle, _currentBaseColor, _config.Opacity, _isDark);
            _hwndSource = PresentationSource.FromVisual(this) as HwndSource;
            _hwndSource?.AddHook(WindowProc);
        };

        Closing += (_, e) =>
        {
            if (!_allowClose)
            {
                e.Cancel = true;
                HidePanel();
            }
        };
    }

    public void SetSettingsPreviewActive(bool active)
    {
        _isSettingsPreviewActive = active;
        if (active)
        {
            _hideTimer.Stop();
            _autoHideWatchdogTimer.Stop();
            ShowPanel();
        }
        else
        {
            UpdateTopmostState();
            UpdateWatchdogState();
            ScheduleHideIfNeeded();
        }
    }

    private void UpdateWatchdogState()
    {
        if (IsVisible && !_config.IsPinned && !_isSettingsPreviewActive && !_isHiding)
        {
            if (!_autoHideWatchdogTimer.IsEnabled)
                _autoHideWatchdogTimer.Start();
        }
        else
        {
            if (_autoHideWatchdogTimer.IsEnabled)
                _autoHideWatchdogTimer.Stop();
        }
    }

    private void ScheduleHideIfNeeded()
    {
        if (!_isDialogOpen && !_isSettingsPreviewActive && !_isDraggingOver && !_config.IsPinned &&
            !Win11Interop.IsCursorInsideWindow(this))
        {
            if (!_hideTimer.IsEnabled)
                _hideTimer.Start();
        }
    }

    private void UpdateTopmostState()
    {
        if (_isSettingsPreviewActive)
        {
            Topmost = true;
            return;
        }

        // Поверх обычных окон (Проводник, браузер и т.д.) закреплённая панель остаётся видимой,
        // но автоматически уходит на задний план при запуске полноэкранной игры или презентации.
        bool fullscreenActive = _config.IgnoreFullscreenApps && Win11Interop.IsFullscreenAppActive();
        bool desiredTopmost = !fullscreenActive;

        if (Topmost != desiredTopmost)
            Topmost = desiredTopmost;

        if (_config.IsPinned && IsVisible)
        {
            if (!_fullscreenMonitorTimer.IsEnabled)
                _fullscreenMonitorTimer.Start();
        }
        else
        {
            if (_fullscreenMonitorTimer.IsEnabled)
                _fullscreenMonitorTimer.Stop();
        }
        UpdateWatchdogState();
    }

    private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if ((msg == WM_DWMCOLORIZATIONCOLORCHANGED || msg == WM_SETTINGCHANGE || msg == WM_THEMECHANGED)
            && _config.ColorMode == ColorMode.SystemTaskbar)
        {
            ScheduleThemeRefresh();
        }
        else if (msg == WM_DEVICECHANGE && _config.ShowDrivesSection)
        {
            Dispatcher.BeginInvoke(RebuildDrivesSection);
        }
        return IntPtr.Zero;
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (_config.ColorMode != ColorMode.SystemTaskbar) return;
        if (e.Category is UserPreferenceCategory.Color
            or UserPreferenceCategory.Desktop
            or UserPreferenceCategory.General
            or UserPreferenceCategory.VisualStyle)
        {
            Dispatcher.BeginInvoke(ScheduleThemeRefresh);
        }
    }

    private void ScheduleThemeRefresh()
    {
        _themeChangeDebounceTimer.Stop();
        _themeChangeDebounceTimer.Start();
    }

    public void ApplyConfig(AppConfig config)
    {
        _config = config;
        _hideTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_config.AutoHideDelayMs, 100, 3000));
        UpdateTopmostState();

        _accentColor = Win11Interop.ParseHexColor(_config.AccentColorHex, Color.FromRgb(0x60, 0xCD, 0xFF));
        _accentBrush = new SolidColorBrush(_accentColor);
        _accentBrush.Freeze();
        PanelLogoPath.Fill = _accentBrush;
        ThisPcIconPath.Stroke = _accentBrush;

        Color baseColor;
        if (_config.ColorMode == ColorMode.SystemTaskbar)
        {
            (baseColor, _isDark) = Win11Interop.GetWindowsTaskbarColor();
        }
        else
        {
            baseColor = Win11Interop.ParseHexColor(_config.CustomColorHex, Color.FromRgb(0x20, 0x20, 0x20));
            _isDark = Win11Interop.IsColorDark(baseColor);
        }

        double clampedOpacity = Math.Clamp(_config.Opacity, 0.20, 1.0);
        byte alpha = _config.GlassStyle switch
        {
            // FrostedBlur: DWM BlurBehind под окном, тонировка плавно меняется от 20% до 85%
            GlassStyle.FrostedBlur => (byte)Math.Round(clampedOpacity * 215),
            // Acrylic: нативный Win11 Acrylic просвечивает сильнее, мягкая тонировка от 10% до 68%
            GlassStyle.Acrylic => (byte)Math.Round(clampedOpacity * 175),
            // Mica: лёгкий оттенок поверх обоев (максимум ~38%), чтобы текстура Mica была заметна
            GlassStyle.Mica => (byte)Math.Round(clampedOpacity * 98),
            // SimpleAlpha: плоская полупрозрачность без размытия, от 20% до 100%
            _ => (byte)Math.Round(clampedOpacity * 255)
        };
        RootBorder.Background = new SolidColorBrush(Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B));

        if (_isDark)
        {
            _primaryText = Brushes.White;
            _secondaryText = new SolidColorBrush(Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF));
            _cardHover = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
            _groupBg = new SolidColorBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF));
            RootBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x42, 0xFF, 0xFF, 0xFF));
            SearchBorder.Background = new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
            SearchBox.Foreground = Brushes.White;
            SearchBox.CaretBrush = Brushes.White;
            SearchPlaceholder.Foreground = new SolidColorBrush(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF));
        }
        else
        {
            _primaryText = new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1C));
            _secondaryText = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x5B));
            _cardHover = new SolidColorBrush(Color.FromArgb(0x1A, 0x00, 0x00, 0x00));
            _groupBg = new SolidColorBrush(Color.FromArgb(0x10, 0x00, 0x00, 0x00));
            RootBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x24, 0x00, 0x00, 0x00));
            SearchBorder.Background = new SolidColorBrush(Color.FromArgb(0x12, 0x00, 0x00, 0x00));
            SearchBox.Foreground = _primaryText;
            SearchBox.CaretBrush = _primaryText;
            SearchPlaceholder.Foreground = _secondaryText;
        }

        TitleText.Foreground = _primaryText;
        ThisPcText.Foreground = _primaryText;
        ThisPcBorder.Background = _isDark
            ? new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF))
            : new SolidColorBrush(Color.FromArgb(0x14, 0x00, 0x00, 0x00));
        ThisPcBorder.BorderBrush = _isDark
            ? new SolidColorBrush(Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF))
            : new SolidColorBrush(Color.FromArgb(0x22, 0x00, 0x00, 0x00));
        AddGroupBtn.Foreground = _primaryText;
        SettingsBtn.Foreground = _primaryText;
        HideBtn.Foreground = _primaryText;
        SearchBorder.Visibility = _config.ShowSearchBar ? Visibility.Visible : Visibility.Collapsed;
        ApplyLocalization();
        UpdatePinVisual();
        UpdateTrashBadge();

        _currentBaseColor = baseColor;
        Win11Interop.ApplyGlassBackdrop(this, _config.GlassStyle, _currentBaseColor, _config.Opacity, _isDark);
        PositionPanel();
        StatusBarBorder.Visibility = _config.ShowStatusBar ? Visibility.Visible : Visibility.Collapsed;
        UpdateStatusTimerState();
        RebuildProfilesBar();
        RebuildWatchers();
        RebuildGroups();
    }

    private void ApplyLocalization()
    {
        PanelIconButton.ToolTip = LocalizationService.T(
            "Нажмите, чтобы выбрать тему расположения приложений",
            "Click to choose app layout theme");
        AddGroupBtn.ToolTip = LocalizationService.T(
            "Создать новую группу / папку",
            "Create a new group / folder");
        SettingsBtn.ToolTip = LocalizationService.T("Настройки", "Settings");
        HideBtn.ToolTip = LocalizationService.T("Скрыть панель (Esc)", "Hide panel (Esc)");
        SearchPlaceholder.Text = LocalizationService.T(
            "Поиск приложений и папок...",
            "Search apps and folders...");
        if (SearchClearBtn is not null)
            SearchClearBtn.ToolTip = LocalizationService.T("Очистить поиск", "Clear search");
        ThisPcBorder.ToolTip = LocalizationService.T("Открыть Этот компьютер", "Open This PC");
        ThisPcText.Text = LocalizationService.T("Компьютер", "This PC");
        TrashDropBorder.ToolTip = LocalizationService.T(
            "Перетащите файл или ярлык сюда, чтобы отправить в корзину. ПКМ — очистить.",
            "Drag a file or shortcut here to recycle or remove it. Right-click to empty.");
        if (TrashOpenMenuItem is not null)
            TrashOpenMenuItem.Header = LocalizationService.T("Открыть корзину", "Open Recycle Bin");
        if (TrashEmptyMenuItem is not null)
            TrashEmptyMenuItem.Header = LocalizationService.T("Очистить корзину", "Empty Recycle Bin");
    }

    private void UpdatePinVisual()
    {
        PinBtn.Background = _config.IsPinned
            ? new SolidColorBrush(Color.FromArgb(0x45, _accentColor.R, _accentColor.G, _accentColor.B))
            : new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
        PinBtn.ToolTip = _config.IsPinned
            ? LocalizationService.T(
                "Закреплено (поверх обычных окон, прячется за полноэкранными играми)",
                "Pinned (stays above regular windows, hides behind fullscreen games)")
            : LocalizationService.T(
                "Закрепить панель на рабочем столе",
                "Pin panel to desktop");
    }

    private void PositionPanel()
    {
        const double edgeGap = 8.0;
        var workArea = Win11Interop.GetMonitorWorkArea(_config.SelectedMonitorDevice);
        Width = Math.Clamp(_config.PanelWidth, 240, 520);
        Height = Math.Min(workArea.Height - 28, Math.Max(420, workArea.Height * 0.88));
        Top = workArea.Top + (workArea.Height - Height) / 2.0;
        Left = _config.Edge == DockEdge.Left
            ? workArea.Left + edgeGap
            : workArea.Right - Width - edgeGap;
    }

    private bool _isHiding;
    private bool _forceHiding;

    public void ShowPanel()
    {
        _hideTimer.Stop();
        UpdateTopmostState();

        // Если панель уже полностью показана и не прячется — не перезапускаем анимацию (убирает мерцание/дёрганье при перетаскивании)
        if (IsVisible && !_isHiding && Opacity >= 0.99 && Math.Abs(SlideTransform.X) < 0.5)
        {
            PanelShown?.Invoke();
            return;
        }

        _isHiding = false;
        _forceHiding = false;
        PositionPanel();

        double offset = _config.Edge == DockEdge.Left ? -34 : 34;
        if (!IsVisible)
        {
            Opacity = 0;
            SlideTransform.X = offset;
            Show();
        }

        var slideEase = new QuinticEase { EasingMode = EasingMode.EaseOut };
        var fadeEase = new CubicEase { EasingMode = EasingMode.EaseOut };
        BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(240)) { EasingFunction = fadeEase });
        SlideTransform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(290)) { EasingFunction = slideEase });
        UpdateTrashBadge();
        UpdateStatusTimerState();
        UpdateWatchdogState();
        PanelShown?.Invoke();
    }

    public void HidePanel(bool force = false)
    {
        if (!IsVisible || (!force && _isSettingsPreviewActive) || _isHiding) return;
        _isHiding = true;
        _forceHiding = force;

        double offset = _config.Edge == DockEdge.Left ? -28 : 28;
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var fade = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (_isHiding && (_forceHiding || !_isSettingsPreviewActive))
            {
                _isHiding = false;
                _forceHiding = false;
                Hide();
                _autoHideWatchdogTimer.Stop();
                _statusTimer.Stop();
                _isDraggingOver = false;
                PanelHidden?.Invoke();
            }
        };

        BeginAnimation(OpacityProperty, fade);
        SlideTransform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(offset, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
    }

    private void Window_MouseEnter(object sender, MouseEventArgs e) => _hideTimer.Stop();

    private void Window_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!_isDialogOpen && !_isSettingsPreviewActive && !_isDraggingOver && !_config.IsPinned)
            _hideTimer.Start();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (!string.IsNullOrEmpty(SearchBox.Text))
                SearchBox.Clear();
            else if (!_config.IsPinned && !_isSettingsPreviewActive)
                HidePanel();
            e.Handled = true;
        }
    }

    private void SearchClear_Click(object sender, RoutedEventArgs e) => SearchBox.Clear();

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchQuery = (SearchBox.Text ?? string.Empty).Trim();
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(_searchQuery) ? Visibility.Visible : Visibility.Collapsed;
        if (SearchClearBtn is not null)
            SearchClearBtn.Visibility = string.IsNullOrEmpty(_searchQuery) ? Visibility.Collapsed : Visibility.Visible;
        RebuildGroups();
    }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        _config.IsPinned = !_config.IsPinned;
        UpdateTopmostState();
        UpdatePinVisual();
        ConfigService.Save(_config);
    }

    private void PanelIconButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        AddLayoutOption(menu, LocalizationService.T("Сетка", "Grid"), LayoutTheme.Grid);
        AddLayoutOption(menu, LocalizationService.T("Список", "List"), LayoutTheme.List);
        AddLayoutOption(menu, LocalizationService.T("Компактный (только иконки)", "Compact (icons only)"), LayoutTheme.Compact);
        AddLayoutOption(menu, LocalizationService.T("Плитки Windows 11", "Windows 11 Tiles"), LayoutTheme.Tiles);
        menu.Items.Add(new Separator());

        var settingsItem = new MenuItem { Header = LocalizationService.T("Настройки...", "Settings...") };
        settingsItem.Click += (_, _) => _openSettings();
        menu.Items.Add(settingsItem);

        var exitItem = new MenuItem { Header = LocalizationService.T("Выйти из EdgeDock", "Exit EdgeDock") };
        exitItem.Click += (_, _) => _exitApp();
        menu.Items.Add(exitItem);

        _isDialogOpen = true;
        menu.Closed += (_, _) => { _isDialogOpen = false; ScheduleHideIfNeeded(); };
        menu.PlacementTarget = PanelIconButton;
        menu.IsOpen = true;
    }

    private void AddLayoutOption(ContextMenu menu, string label, LayoutTheme theme)
    {
        var item = new MenuItem
        {
            Header = label,
            IsCheckable = true,
            IsChecked = _config.Layout == theme
        };
        item.Click += (_, _) =>
        {
            _config.Layout = theme;
            ConfigService.Save(_config);
            RebuildGroups();
        };
        menu.Items.Add(item);
    }

    private void RebuildWatchers()
    {
        DisposeWatchers();

        foreach (var group in _config.Groups)
        {
            if (string.IsNullOrWhiteSpace(group.LinkedFolderPath) || !Directory.Exists(group.LinkedFolderPath))
                continue;

            try
            {
                var watcher = new FileSystemWatcher(group.LinkedFolderPath)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                    EnableRaisingEvents = true
                };
                watcher.Created += OnWatchedFolderChanged;
                watcher.Deleted += OnWatchedFolderChanged;
                watcher.Renamed += OnWatchedFolderChanged;
                _watchers.Add(watcher);
            }
            catch { }
        }
    }

    private void OnWatchedFolderChanged(object sender, FileSystemEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _watcherDebounceTimer.Stop();
            _watcherDebounceTimer.Start();
        });
    }

    private void DisposeWatchers()
    {
        foreach (var w in _watchers)
        {
            try
            {
                w.EnableRaisingEvents = false;
                w.Created -= OnWatchedFolderChanged;
                w.Deleted -= OnWatchedFolderChanged;
                w.Renamed -= OnWatchedFolderChanged;
                w.Dispose();
            }
            catch { }
        }
        _watchers.Clear();
    }

    private List<ShortcutItem> GetDisplayedItems(ShortcutGroup group)
    {
        IEnumerable<ShortcutItem> source = group.Items;

        if (!string.IsNullOrWhiteSpace(group.LinkedFolderPath) && Directory.Exists(group.LinkedFolderPath))
        {
            try
            {
                var liveItems = new List<ShortcutItem>();
                foreach (var dir in Directory.EnumerateDirectories(group.LinkedFolderPath).Take(30))
                {
                    liveItems.Add(new ShortcutItem
                    {
                        Name = Path.GetFileName(dir),
                        TargetPath = dir,
                        IsFolder = true
                    });
                }
                foreach (var file in Directory.EnumerateFiles(group.LinkedFolderPath).Take(40))
                {
                    liveItems.Add(new ShortcutItem
                    {
                        Name = Path.GetFileNameWithoutExtension(file),
                        TargetPath = file,
                        IsFolder = false
                    });
                }
                source = liveItems;
            }
            catch { }
        }

        if (!string.IsNullOrEmpty(_searchQuery))
        {
            source = source.Where(i => i.Name.Contains(_searchQuery, StringComparison.CurrentCultureIgnoreCase));
        }

        return source.ToList();
    }


    private void UpdateStatusTimerState()
    {
        if (IsVisible && _config.ShowStatusBar && !_isHiding)
        {
            RefreshStatusBar();
            if (!_statusTimer.IsEnabled)
                _statusTimer.Start();
        }
        else
        {
            if (_statusTimer.IsEnabled)
                _statusTimer.Stop();
        }
    }

    private void RefreshStatusBar()
    {
        if (!_config.ShowStatusBar || StatusCpuText is null || StatusRamText is null) return;
        var (cpu, ram) = Win11Interop.GetSystemCpuAndRamUsage();
        StatusCpuText.Text = $"CPU: {cpu}%";
        StatusRamText.Text = $"RAM: {ram}%";
        StatusCpuText.Foreground = _secondaryText;
        StatusRamText.Foreground = _secondaryText;

        double barMaxW = Math.Max(40, (ActualWidth > 0 ? ActualWidth : _config.PanelWidth) - 56) / 2.0 - 6;
        if (StatusCpuFill is not null)
        {
            StatusCpuFill.Width = barMaxW * (cpu / 100.0);
            StatusCpuFill.Background = cpu >= 90
                ? new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B))
                : cpu >= 75
                    ? new SolidColorBrush(Color.FromRgb(0xFF, 0xB8, 0x4D))
                    : _accentBrush;
        }
        if (StatusRamFill is not null)
        {
            StatusRamFill.Width = barMaxW * (ram / 100.0);
            StatusRamFill.Background = ram >= 90
                ? new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B))
                : ram >= 80
                    ? new SolidColorBrush(Color.FromRgb(0xFF, 0xB8, 0x4D))
                    : _accentBrush;
        }
        StatusBarBorder.Background = _isDark
            ? new SolidColorBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF))
            : new SolidColorBrush(Color.FromArgb(0x10, 0x00, 0x00, 0x00));
    }

    private void RebuildDrivesSection()
    {
        if (DrivesContainer is null) return;
        DrivesContainer.Children.Clear();

        if (!_config.ShowDrivesSection || !string.IsNullOrWhiteSpace(_searchQuery))
            return;

        DriveInfo[] drives;
        try
        {
            drives = DriveInfo.GetDrives()
                .Where(d => d.IsReady && (d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable))
                .OrderBy(d => d.DriveType == DriveType.Removable ? 0 : 1)
                .ThenBy(d => d.Name)
                .ToArray();
        }
        catch { return; }

        if (drives.Length == 0) return;

        var card = new Border
        {
            Background = _groupBg,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(7, 6, 7, 6),
            Margin = new Thickness(0, 0, 0, 8)
        };

        var root = new StackPanel();
        var header = new Grid { Margin = new Thickness(2, 0, 2, _drivesExpanded ? 5 : 0) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var hdrIcon = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M4,6 C4,4.9 4.9,4 6,4 L18,4 C19.1,4 20,4.9 20,6 L20,18 C20,19.1 19.1,20 18,20 L6,20 C4.9,20 4,19.1 4,18 Z M7,15 L17,15 M15,17.5 A1,1 0 1 1 15.01,17.5"),
            Stroke = _accentBrush,
            StrokeThickness = 1.6,
            Width = 14, Height = 14,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(hdrIcon, 0);
        header.Children.Add(hdrIcon);

        int usbCount = drives.Count(d => d.DriveType == DriveType.Removable);
        string drivesBase = LocalizationService.T("Диски и USB", "Drives & USB");
        string titleText = usbCount > 0 ? $"{drivesBase} ({usbCount} USB)" : drivesBase;
        var hdrLabel = new TextBlock
        {
            Text = titleText,
            Foreground = _primaryText,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(7, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(hdrLabel, 1);
        header.Children.Add(hdrLabel);

        var toggleBtn = new Button
        {
            Style = (Style)Application.Current.Resources["FluentIconButton"],
            Content = _drivesExpanded ? "▾" : "▸",
            Width = 22, Height = 22,
            FontSize = 11,
            Foreground = _secondaryText
        };
        toggleBtn.Click += (_, _) =>
        {
            _drivesExpanded = !_drivesExpanded;
            RebuildDrivesSection();
        };
        Grid.SetColumn(toggleBtn, 2);
        header.Children.Add(toggleBtn);
        root.Children.Add(header);

        if (_drivesExpanded)
        {
            foreach (var d in drives)
            {
                bool isUsb = d.DriveType == DriveType.Removable;
                string letter = d.Name.TrimEnd('\\');
                string label = string.IsNullOrWhiteSpace(d.VolumeLabel)
                    ? (isUsb
                        ? LocalizationService.T("USB-накопитель", "USB Drive")
                        : LocalizationService.T("Локальный диск", "Local Disk"))
                    : d.VolumeLabel;

                double totalGb = d.TotalSize / (1024.0 * 1024 * 1024);
                double freeGb = d.TotalFreeSpace / (1024.0 * 1024 * 1024);
                double usedRatio = totalGb > 0 ? Math.Clamp((totalGb - freeGb) / totalGb, 0, 1) : 0;

                var driveRow = new Border
                {
                    Background = _isDark
                        ? new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF))
                        : new SolidColorBrush(Color.FromArgb(0x0E, 0x00, 0x00, 0x00)),
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(8, 5, 8, 5),
                    Margin = new Thickness(0, 2, 0, 2),
                    Cursor = Cursors.Hand,
                    AllowDrop = true,
                    ToolTip = LocalizationService.T(
                        $"{label} ({letter}) — свободно {freeGb:F1} ГБ из {totalGb:F1} ГБ\nПеретащите файл сюда, чтобы скопировать на диск.",
                        $"{label} ({letter}) — {freeGb:F1} GB free of {totalGb:F1} GB\nDrag a file here to copy it to this drive.") 
                };

                var rowStack = new StackPanel();
                var topLine = new Grid();
                topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var badge = new TextBlock
                {
                    Text = isUsb ? "USB" : letter,
                    FontSize = 9.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = isUsb ? new SolidColorBrush(Win11Interop.GetContrastTextColor(_accentColor)) : _primaryText,
                    Margin = new Thickness(0)
                };
                var badgeBg = new Border
                {
                    Background = isUsb ? _accentBrush : new SolidColorBrush(Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF)),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(5, 1, 5, 1),
                    Margin = new Thickness(0, 0, 7, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = badge
                };
                Grid.SetColumn(badgeBg, 0);
                topLine.Children.Add(badgeBg);

                var nameTxt = new TextBlock
                {
                    Text = isUsb ? $"{label} ({letter})" : label,
                    Foreground = _primaryText,
                    FontSize = 11.5,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(nameTxt, 1);
                topLine.Children.Add(nameTxt);

                var freeTxt = new TextBlock
                {
                    Text = LocalizationService.T($"{freeGb:F1} ГБ", $"{freeGb:F1} GB"),
                    Foreground = _secondaryText,
                    FontSize = 10.5,
                    Margin = new Thickness(6, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(freeTxt, 2);
                topLine.Children.Add(freeTxt);
                rowStack.Children.Add(topLine);

                var track = new Border
                {
                    Height = 3,
                    CornerRadius = new CornerRadius(2),
                    Background = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
                    Margin = new Thickness(0, 4, 0, 0),
                    ClipToBounds = true
                };
                var fillColor = usedRatio >= 0.92
                    ? Color.FromRgb(0xFF, 0x6B, 0x6B)
                    : usedRatio >= 0.80
                        ? Color.FromRgb(0xFF, 0xB8, 0x4D)
                        : _accentColor;
                double trackW = Math.Max(120, _config.PanelWidth - 78);
                track.Child = new Border
                {
                    Height = 3,
                    Width = trackW * usedRatio,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    CornerRadius = new CornerRadius(2),
                    Background = new SolidColorBrush(fillColor)
                };
                rowStack.Children.Add(track);
                driveRow.Child = rowStack;

                string rootPath = d.Name;
                driveRow.MouseEnter += (_, _) => driveRow.Background = _cardHover;
                driveRow.MouseLeave += (_, _) => driveRow.Background = _isDark
                    ? new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF))
                    : new SolidColorBrush(Color.FromArgb(0x0E, 0x00, 0x00, 0x00));
                driveRow.MouseLeftButtonUp += (_, _) => LaunchPath(rootPath);

                driveRow.DragOver += (_, e) =>
                {
                    _isDraggingOver = true;
                    _hideTimer.Stop();
                    e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                    driveRow.Background = new SolidColorBrush(Color.FromArgb(0x38, _accentColor.R, _accentColor.G, _accentColor.B));
                    e.Handled = true;
                };
                driveRow.DragLeave += (_, _) => driveRow.Background = _isDark
                    ? new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF))
                    : new SolidColorBrush(Color.FromArgb(0x0E, 0x00, 0x00, 0x00));
                driveRow.Drop += async (_, e) =>
                {
                    _isDraggingOver = false;
                    driveRow.Background = _isDark
                        ? new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF))
                        : new SolidColorBrush(Color.FromArgb(0x0E, 0x00, 0x00, 0x00));
                    if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files)
                    {
                        await System.Threading.Tasks.Task.Run(() =>
                        {
                            foreach (var src in files)
                            {
                                try
                                {
                                    if (File.Exists(src))
                                        File.Copy(src, Path.Combine(rootPath, Path.GetFileName(src)), overwrite: false);
                                }
                                catch { }
                            }
                        });
                        RebuildDrivesSection();
                    }
                    e.Handled = true;
                };

                var ctx = new ContextMenu();
                var openMi = new MenuItem { Header = LocalizationService.T("Открыть диск", "Open drive") };
                openMi.Click += (_, _) => LaunchPath(rootPath);
                ctx.Items.Add(openMi);
                if (isUsb)
                {
                    ctx.Items.Add(new Separator());
                    var ejectMi = new MenuItem { Header = LocalizationService.T("Безопасное извлечение", "Safely eject") };
                    ejectMi.Click += (_, _) =>
                    {
                        bool ok = Win11Interop.TryEjectDrive(rootPath);
                        if (ok) RebuildDrivesSection();
                    };
                    ctx.Items.Add(ejectMi);
                }
                ctx.Opened += (_, _) => { _isDialogOpen = true; _hideTimer.Stop(); };
                ctx.Closed += (_, _) => { _isDialogOpen = false; ScheduleHideIfNeeded(); };
                driveRow.ContextMenu = ctx;

                root.Children.Add(driveRow);
            }
        }

        card.Child = root;
        DrivesContainer.Children.Add(card);
    }

    private void RebuildProfilesBar()
    {
        if (ProfilesBar is null) return;
        _config.EnsureProfiles();
        ProfilesBar.Children.Clear();

        var activeFg = new SolidColorBrush(Win11Interop.GetContrastTextColor(_accentColor));

        foreach (var profile in _config.Profiles)
        {
            bool isActive = profile.Id == _config.ActiveProfileId;
            var btn = new Button
            {
                Style = (Style)Application.Current.Resources["FluentIconButton"],
                Content = profile.Name,
                FontSize = 11.5,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 5, 0),
                Background = isActive ? _accentBrush : _groupBg,
                Foreground = isActive ? activeFg : _primaryText
            };
            var captured = profile;
            btn.Click += (_, _) =>
            {
                if (_config.ActiveProfileId == captured.Id) return;
                _config.SwitchProfile(captured.Id);
                ConfigService.Save(_config);
                RebuildProfilesBar();
                RebuildWatchers();
                RebuildGroups();
            };

            var pMenu = new ContextMenu();
            var renItem = new MenuItem { Header = LocalizationService.T("Переименовать профиль", "Rename profile") };
            renItem.Click += (_, _) =>
            {
                string? newName = PromptText(LocalizationService.T("Переименовать профиль", "Rename profile"), LocalizationService.T("Название профиля:", "Profile name:"), captured.Name);
                if (!string.IsNullOrWhiteSpace(newName))
                {
                    captured.Name = newName.Trim();
                    ConfigService.Save(_config);
                    RebuildProfilesBar();
                }
            };
            pMenu.Items.Add(renItem);

            if (_config.Profiles.Count > 1)
            {
                pMenu.Items.Add(new Separator());
                var delItem = new MenuItem { Header = LocalizationService.T("Удалить профиль", "Delete profile") };
                delItem.Click += (_, _) =>
                {
                    _config.Profiles.Remove(captured);
                    _config.EnsureProfiles();
                    ConfigService.Save(_config);
                    RebuildProfilesBar();
                    RebuildWatchers();
                    RebuildGroups();
                };
                pMenu.Items.Add(delItem);
            }
            pMenu.Opened += (_, _) => { _isDialogOpen = true; _hideTimer.Stop(); };
            pMenu.Closed += (_, _) => { _isDialogOpen = false; ScheduleHideIfNeeded(); };
            btn.ContextMenu = pMenu;

            ProfilesBar.Children.Add(btn);
        }

        var addProfBtn = new Button
        {
            Style = (Style)Application.Current.Resources["FluentIconButton"],
            Content = "+",
            ToolTip = LocalizationService.T("Создать новый профиль", "Create new profile"),
            Width = 24,
            Height = 24,
            FontSize = 13,
            Background = _groupBg,
            Foreground = _secondaryText
        };
        addProfBtn.Click += (_, _) =>
        {
            string? name = PromptText(LocalizationService.T("Новый профиль", "New profile"), LocalizationService.T("Введите название профиля (например, Работа):", "Enter profile name (e.g., Work):"), string.Empty);
            if (string.IsNullOrWhiteSpace(name)) return;
            var np = new DockProfile
            {
                Name = name.Trim(),
                Groups = new List<ShortcutGroup> { new() { Name = LocalizationService.T("Общее", "General"), IconKey = "folder", IsExpanded = true } }
            };
            _config.Profiles.Add(np);
            _config.SwitchProfile(np.Id);
            ConfigService.Save(_config);
            RebuildProfilesBar();
            RebuildWatchers();
            RebuildGroups();
        };
        ProfilesBar.Children.Add(addProfBtn);
    }

    private string? PromptText(string title, string label, string defaultText)
    {
        _isDialogOpen = true;
        try
        {
            var dlg = new Window
            {
                Title = title,
                Width = 340,
                Height = 165,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                Background = new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x26)),
                Foreground = Brushes.White,
                Topmost = true
            };
            dlg.SourceInitialized += (_, _) => Win11Interop.ApplyWindows11Style(dlg, isDark: true, useAcrylic: false);

            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(new TextBlock { Text = label, FontSize = 12.5, Margin = new Thickness(0, 0, 0, 8) });
            var tb = new TextBox
            {
                Text = defaultText,
                Height = 30,
                Padding = new Thickness(8, 4, 8, 4),
                Background = new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1D)),
                Foreground = Brushes.White,
                CaretBrush = Brushes.White,
                BorderBrush = _accentBrush,
                BorderThickness = new Thickness(1),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            root.Children.Add(tb);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var ok = new Button
            {
                Style = (Style)Application.Current.Resources["FluentIconButton"],
                Content = "OK",
                Width = 72,
                Height = 28,
                Background = _accentBrush,
                Foreground = new SolidColorBrush(Win11Interop.GetContrastTextColor(_accentColor)),
                BorderThickness = new Thickness(0),
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 8, 0),
                IsDefault = true
            };
            ok.Click += (_, _) => { dlg.DialogResult = true; dlg.Close(); };
            var cancel = new Button
            {
                Style = (Style)Application.Current.Resources["FluentIconButton"],
                Content = LocalizationService.T("Отмена", "Cancel"),
                Width = 72,
                Height = 28,
                Background = new SolidColorBrush(Color.FromRgb(0x36, 0x36, 0x3C)),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                IsCancel = true
            };
            btns.Children.Add(ok);
            btns.Children.Add(cancel);
            root.Children.Add(btns);
            dlg.Content = root;
            dlg.Loaded += (_, _) => { tb.Focus(); tb.SelectAll(); };

            return dlg.ShowDialog() == true ? tb.Text : null;
        }
        finally
        {
            _isDialogOpen = false;
            ScheduleHideIfNeeded();
        }
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _spotlightPrimaryAction is not null)
        {
            _spotlightPrimaryAction.Invoke();
            e.Handled = true;
        }
    }

    private void UpdateSpotlightResults()
    {
        _spotlightPrimaryAction = null;
        if (SpotlightContainer is null) return;
        SpotlightContainer.Children.Clear();

        if (string.IsNullOrWhiteSpace(_searchQuery)) return;

        // 1. Встроенный калькулятор
        if (TryEvaluateMath(_searchQuery, out string calcResult))
        {
            Action copyAction = () =>
            {
                try { Clipboard.SetText(calcResult); } catch { }
                SearchBox.Clear();
            };
            _spotlightPrimaryAction = copyAction;
            SpotlightContainer.Children.Add(CreateSpotlightCard($"= {calcResult}", LocalizationService.T("Нажмите Enter, чтобы скопировать результат", "Press Enter to copy result"), copyAction));
            return;
        }

        // 2. Быстрое открытие URL
        if (LooksLikeUrl(_searchQuery))
        {
            string fullUrl = _searchQuery.Contains("://", StringComparison.Ordinal) ? _searchQuery : "https://" + _searchQuery;
            Action openUrlAction = () => LaunchUrl(fullUrl);
            _spotlightPrimaryAction = openUrlAction;
            SpotlightContainer.Children.Add(CreateSpotlightCard(LocalizationService.T($"Открыть {fullUrl}", $"Open {fullUrl}"), LocalizationService.T("Нажмите Enter для перехода в браузер", "Press Enter to open in browser"), openUrlAction));
            return;
        }

        // 3. Первое совпадение среди ярлыков для быстрого запуска по Enter
        foreach (var group in _config.Groups)
        {
            var match = GetDisplayedItems(group).FirstOrDefault();
            if (match is not null)
            {
                _spotlightPrimaryAction = () =>
                {
                    if (match.IsUrl) LaunchUrl(match.TargetPath);
                    else LaunchPath(match.TargetPath, match.Arguments, match);
                };
                break;
            }
        }
    }

    private Border CreateSpotlightCard(string title, string subtitle, Action onClick)
    {
        var card = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x2E, _accentColor.R, _accentColor.G, _accentColor.B)),
            BorderBrush = _accentBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 8),
            Cursor = Cursors.Hand
        };
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = title, Foreground = _primaryText, FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        sp.Children.Add(new TextBlock { Text = subtitle, Foreground = _secondaryText, FontSize = 10.5, Margin = new Thickness(0, 2, 0, 0) });
        card.Child = sp;
        card.MouseLeftButtonUp += (_, _) => onClick();
        return card;
    }

    private static bool TryEvaluateMath(string input, out string result)
    {
        result = string.Empty;
        string s = input.Replace(',', '.').Trim();
        if (s.Length < 3) return false;
        if (!s.Any(c => c is '+' or '-' or '*' or '/')) return false;
        if (!s.All(c => char.IsDigit(c) || c is '+' or '-' or '*' or '/' or '(' or ')' or '.' or ' ')) return false;
        try
        {
            var val = new DataTable().Compute(s, null);
            if (val is null || val is DBNull) return false;
            double d = Convert.ToDouble(val);
            if (double.IsNaN(d) || double.IsInfinity(d)) return false;
            result = d.ToString("G10");
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool LooksLikeUrl(string input)
    {
        string s = input.Trim();
        if (s.Contains(' ')) return false;
        if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return true;
        return s.Contains('.') && !s.StartsWith('.') && !s.EndsWith('.') &&
               Uri.TryCreate("https://" + s, UriKind.Absolute, out var uri) &&
               uri.Host.Contains('.') && uri.Host.Length >= 4;
    }

    private void LaunchUrl(string url)
    {
        try
        {
            string normalized = url.Contains("://", StringComparison.Ordinal) ? url : "https://" + url;
            Process.Start(new ProcessStartInfo(normalized) { UseShellExecute = true });
        }
        catch { }
    }

    private void RebuildGroups()
    {
        UpdateSpotlightResults();
        RebuildDrivesSection();
        GroupsContainer.Children.Clear();

        for (int idx = 0; idx < _config.Groups.Count; idx++)
        {
            var group = _config.Groups[idx];
            var items = GetDisplayedItems(group);

            if (!string.IsNullOrEmpty(_searchQuery) && items.Count == 0)
                continue;

            var groupCard = new Border
            {
                Background = _groupBg,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(6.5),
                Margin = new Thickness(0, 0, 0, 8),
                AllowDrop = true,
                Tag = group
            };

            groupCard.DragOver += GroupCard_DragOver;
            groupCard.DragLeave += GroupCard_DragLeave;
            groupCard.Drop += GroupCard_Drop;

            var stack = new StackPanel();
            var header = new Grid { Margin = new Thickness(2, 0, 2, (group.IsExpanded || !string.IsNullOrEmpty(_searchQuery)) ? 6 : 0) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconBtn = new Button
            {
                Style = (Style)Application.Current.Resources["FluentIconButton"],
                Width = 26,
                Height = 26,
                ToolTip = LocalizationService.T("Сменить иконку группы", "Change group icon"),
                Content = new System.Windows.Shapes.Path
                {
                    Data = IconPackService.GetGeometry(group.IconKey),
                    Fill = _accentBrush,
                    Width = 15,
                    Height = 15,
                    Stretch = Stretch.Uniform
                }
            };
            iconBtn.Click += (_, _) => ShowIconPickerPopup(iconBtn, group);
            Grid.SetColumn(iconBtn, 0);
            header.Children.Add(iconBtn);

            var titleHost = new Grid { Margin = new Thickness(6, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
            string suffix = !string.IsNullOrWhiteSpace(group.LinkedFolderPath) ? " • live" : string.Empty;
            var nameText = new TextBlock
            {
                Text = group.Name + suffix,
                Foreground = _primaryText,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            nameText.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount == 2)
                {
                    StartInlineRename(titleHost, nameText, group);
                    e.Handled = true;
                }
                else
                {
                    _groupDragStartPoint = e.GetPosition(this);
                    _draggedGroup = group;
                }
            };
            nameText.MouseMove += (_, e) =>
            {
                if (e.LeftButton != MouseButtonState.Pressed || _draggedGroup != group)
                    return;
                Point pos = e.GetPosition(this);
                if (Math.Abs(pos.X - _groupDragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(pos.Y - _groupDragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
                    return;

                var dragData = new DataObject(InternalGroupDragFormat, group.Id);
                _isDialogOpen = true;
                try
                {
                    DragDrop.DoDragDrop(nameText, dragData, DragDropEffects.Move);
                }
                finally
                {
                    _isDialogOpen = false;
                    _isDraggingOver = false;
                    _draggedGroup = null;
                    ScheduleHideIfNeeded();
                }
            };
            nameText.ContextMenu = BuildGroupContextMenu(group, idx, titleHost, nameText);
            titleHost.Children.Add(nameText);
            Grid.SetColumn(titleHost, 1);
            header.Children.Add(titleHost);

            var addBtn = new Button
            {
                Style = (Style)Application.Current.Resources["FluentIconButton"],
                Content = string.IsNullOrWhiteSpace(group.LinkedFolderPath) ? "+" : "↗",
                Width = 24,
                Height = 24,
                FontSize = 13,
                Foreground = _secondaryText,
                ToolTip = string.IsNullOrWhiteSpace(group.LinkedFolderPath)
                    ? LocalizationService.T("Добавить приложение или папку", "Add app or folder")
                    : LocalizationService.T("Открыть привязанную папку", "Open linked folder") 
            };
            addBtn.Click += (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(group.LinkedFolderPath))
                    LaunchPath(group.LinkedFolderPath);
                else
                    OpenAppPickerForGroup(group);
            };
            Grid.SetColumn(addBtn, 2);
            header.Children.Add(addBtn);

            var chevron = new Button
            {
                Style = (Style)Application.Current.Resources["FluentIconButton"],
                Content = group.IsExpanded ? "▾" : "▸",
                Width = 22,
                Height = 24,
                FontSize = 11,
                Foreground = _secondaryText
            };
            chevron.Click += (_, _) =>
            {
                group.IsExpanded = !group.IsExpanded;
                ConfigService.Save(_config);
                RebuildGroups();
            };
            Grid.SetColumn(chevron, 3);
            header.Children.Add(chevron);

            stack.Children.Add(header);

            if (_pendingRenameGroupId == group.Id)
            {
                _pendingRenameGroupId = null;
                var capHost = titleHost;
                var capText = nameText;
                var capGroup = group;
                Dispatcher.BeginInvoke(() => StartInlineRename(capHost, capText, capGroup), DispatcherPriority.Loaded);
            }

            if (group.IsExpanded || !string.IsNullOrEmpty(_searchQuery))
            {
                double innerGridW = Math.Max(180, _config.PanelWidth - 52);
                int iconPxForCols = Math.Clamp(_config.IconSize, 16, 64);
                Panel itemsPanel = _config.Layout switch
                {
                    LayoutTheme.List => new StackPanel(),
                    LayoutTheme.Compact => new UniformGrid { Columns = Math.Max(3, (int)Math.Floor(innerGridW / (iconPxForCols + 16))) },
                    LayoutTheme.Tiles => new UniformGrid { Columns = innerGridW >= 320 ? 3 : 2 },
                    _ => new UniformGrid { Columns = Math.Max(2, (int)Math.Floor(innerGridW / Math.Max(66, iconPxForCols + 36))) }
                };

                if (items.Count == 0)
                {
                    if (string.IsNullOrWhiteSpace(group.LinkedFolderPath))
                    {
                        var quickAdd = new Button
                        {
                            Style = (Style)Application.Current.Resources["FluentIconButton"],
                            Content = LocalizationService.T("+ Добавить приложение", "+ Add app"),
                            FontSize = 11,
                            Padding = new Thickness(10, 5, 10, 5),
                            Margin = new Thickness(4, 3, 4, 3),
                            Background = _isDark
                                ? new SolidColorBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF))
                                : new SolidColorBrush(Color.FromArgb(0x10, 0x00, 0x00, 0x00)),
                            Foreground = _secondaryText
                        };
                        quickAdd.Click += (_, _) => OpenAppPickerForGroup(group);
                        itemsPanel = new StackPanel();
                        itemsPanel.Children.Add(quickAdd);
                    }
                    else
                    {
                        itemsPanel.Children.Add(new TextBlock
                        {
                            Text = LocalizationService.T("Папка пуста", "Folder is empty"),
                            FontSize = 10.5,
                            Foreground = _secondaryText,
                            Margin = new Thickness(6, 4, 6, 4)
                        });
                    }
                }
                else
                {
                    foreach (var item in items)
                    {
                        itemsPanel.Children.Add(CreateShortcutElement(group, item, isLiveFolderItem: !string.IsNullOrWhiteSpace(group.LinkedFolderPath)));
                    }
                }

                stack.Children.Add(itemsPanel);
            }

            groupCard.Child = stack;
            GroupsContainer.Children.Add(groupCard);
        }
    }

    private void StartInlineRename(Grid host, TextBlock nameText, ShortcutGroup group)
    {
        _isDialogOpen = true;
        nameText.Visibility = Visibility.Collapsed;

        var box = new TextBox
        {
            Text = group.Name,
            FontSize = 12.5,
            Padding = new Thickness(4, 1, 4, 1),
            Background = new SolidColorBrush(Color.FromRgb(0x2E, 0x2E, 0x32)),
            Foreground = Brushes.White,
            CaretBrush = Brushes.White,
            BorderBrush = _accentBrush,
            BorderThickness = new Thickness(1)
        };

        void Finish(bool save)
        {
            if (save && !string.IsNullOrWhiteSpace(box.Text))
            {
                group.Name = box.Text.Trim();
                ConfigService.Save(_config);
            }
            host.Children.Remove(box);
            nameText.Visibility = Visibility.Visible;
            _isDialogOpen = false;
            RebuildGroups();
        }

        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Finish(true);
            else if (e.Key == Key.Escape) Finish(false);
        };
        box.LostFocus += (_, _) => Finish(true);

        host.Children.Add(box);
        box.Focus();
        box.SelectAll();
    }

    private void ShowIconPickerPopup(FrameworkElement anchor, ShortcutGroup group)
    {
        var popup = new Popup
        {
            PlacementTarget = anchor,
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true
        };

        var panel = new WrapPanel { Width = 176, Margin = new Thickness(6) };
        foreach (var opt in IconPackService.All)
        {
            var btn = new Button
            {
                Style = (Style)Application.Current.Resources["FluentIconButton"],
                Width = 36,
                Height = 36,
                Margin = new Thickness(4),
                ToolTip = IconPackService.GetLocalizedLabel(opt.Key),
                Background = string.Equals(group.IconKey, opt.Key, StringComparison.OrdinalIgnoreCase)
                    ? new SolidColorBrush(Color.FromArgb(0x45, _accentColor.R, _accentColor.G, _accentColor.B))
                    : new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)),
                Content = new System.Windows.Shapes.Path
                {
                    Data = IconPackService.GetGeometry(opt.Key),
                    Fill = _accentBrush,
                    Width = 17,
                    Height = 17,
                    Stretch = Stretch.Uniform
                }
            };
            btn.Click += (_, _) =>
            {
                group.IconKey = opt.Key;
                ConfigService.Save(_config);
                popup.IsOpen = false;
                RebuildGroups();
            };
            panel.Children.Add(btn);
        }

        popup.Child = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x28, 0x28, 0x2B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x44, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Child = panel
        };

        _isDialogOpen = true;
        popup.Closed += (_, _) => { _isDialogOpen = false; ScheduleHideIfNeeded(); };
        popup.IsOpen = true;
    }

    private FrameworkElement CreateShortcutElement(ShortcutGroup group, ShortcutItem item, bool isLiveFolderItem)
    {
        int iconPx = Math.Clamp(_config.IconSize, 16, 64);
        double availableW = Math.Max(160, _config.PanelWidth - 58);
        double labelFontSize = Math.Clamp(iconPx * 0.34, 8.5, 11.5);

        var btn = new Button
        {
            Style = (Style)Application.Current.Resources["FluentIconButton"],
            Background = _config.Layout == LayoutTheme.Tiles ? _cardHover : Brushes.Transparent,
            Padding = new Thickness(4),
            Margin = new Thickness(2),
            ToolTip = $"{item.Name}\n{item.TargetPath}"
        };

        var iconImg = new Image
        {
            Source = (item.IsUrl && FaviconService.LoadImage(item.CustomIconPath ?? FaviconService.GetCachedPath(item.TargetPath)) is ImageSource fav)
                ? fav
                : (item.IsUrl ? null : IconExtractorService.GetIcon(item.TargetPath, item.IsFolder)),
            Width = iconPx,
            Height = iconPx,
            Stretch = Stretch.Uniform
        };
        iconImg.UseLayoutRounding = true;
        iconImg.SnapsToDevicePixels = true;
        RenderOptions.SetBitmapScalingMode(iconImg, BitmapScalingMode.HighQuality);

        switch (_config.Layout)
        {
            case LayoutTheme.Compact:
                btn.HorizontalAlignment = HorizontalAlignment.Stretch;
                btn.Height = iconPx + 14;
                btn.Content = iconImg;
                break;

            case LayoutTheme.List:
                btn.HorizontalContentAlignment = HorizontalAlignment.Left;
                btn.HorizontalAlignment = HorizontalAlignment.Stretch;
                btn.MinHeight = iconPx + 10;
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(iconImg);
                row.Children.Add(new TextBlock
                {
                    Text = item.Name,
                    Foreground = _primaryText,
                    FontSize = Math.Clamp(iconPx * 0.38, 10, 13.5),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 4, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                btn.Content = row;
                break;

            case LayoutTheme.Tiles:
                btn.HorizontalAlignment = HorizontalAlignment.Stretch;
                btn.VerticalAlignment = VerticalAlignment.Stretch;
                btn.Margin = new Thickness(3);
                btn.Padding = new Thickness(6, 9, 6, 8);
                btn.Background = _isDark
                    ? new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF))
                    : new SolidColorBrush(Color.FromArgb(0x18, 0x00, 0x00, 0x00));
                btn.BorderBrush = _isDark
                    ? new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF))
                    : new SolidColorBrush(Color.FromArgb(0x20, 0x00, 0x00, 0x00));
                btn.BorderThickness = new Thickness(1);
                var tileStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                tileStack.Children.Add(iconImg);
                tileStack.Children.Add(new TextBlock
                {
                    Text = item.Name,
                    Foreground = _primaryText,
                    FontSize = Math.Clamp(iconPx * 0.33, 9.5, 11.5),
                    FontWeight = FontWeights.Medium,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    MaxHeight = 32,
                    Margin = new Thickness(0, 5, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                btn.Content = tileStack;
                break;

            default: // Grid (равномерные колонки + подпись до 2 строк)
                btn.HorizontalAlignment = HorizontalAlignment.Stretch;
                btn.VerticalAlignment = VerticalAlignment.Top;
                btn.Padding = new Thickness(3, 5, 3, 8);
                var gridStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
                gridStack.Children.Add(iconImg);
                gridStack.Children.Add(new TextBlock
                {
                    Text = item.Name,
                    Foreground = _primaryText,
                    FontSize = labelFontSize,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    MaxHeight = Math.Max(26, labelFontSize * 2.8),
                    Margin = new Thickness(0, 3, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                btn.Content = gridStack;
                break;
        }

                btn.MouseEnter += (_, _) => btn.Background = _cardHover;
        btn.MouseLeave += (_, _) => btn.Background = _config.Layout == LayoutTheme.Tiles
            ? (_isDark
                ? new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF))
                : new SolidColorBrush(Color.FromArgb(0x18, 0x00, 0x00, 0x00)))
            : Brushes.Transparent;
        btn.Click += (_, _) => { if (item.IsUrl) LaunchUrl(item.TargetPath); else LaunchPath(item.TargetPath, item.Arguments, item); };

        if (!isLiveFolderItem)
        {
            btn.PreviewMouseLeftButtonDown += (_, e) =>
            {
                _dragStartPoint = e.GetPosition(this);
                _draggedItem = item;
                _draggedFromGroup = group;
            };
            btn.PreviewMouseMove += (_, e) =>
            {
                if (e.LeftButton != MouseButtonState.Pressed || _draggedItem is null || _draggedFromGroup is null)
                    return;

                Point pos = e.GetPosition(this);
                if (Math.Abs(pos.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(pos.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
                    return;

                var dragData = new DataObject(InternalDragFormat, _draggedItem.Id);
                _isDialogOpen = true;
                try
                {
                    DragDrop.DoDragDrop(btn, dragData, DragDropEffects.Move);
                }
                finally
                {
                    _isDialogOpen = false;
                    _isDraggingOver = false;
                    _draggedItem = null;
                    _draggedFromGroup = null;
                    ScheduleHideIfNeeded();
                }
            };
        }

        var ctx = new ContextMenu();
        var openItem = new MenuItem { Header = LocalizationService.T("Открыть", "Open") };
        openItem.Click += (_, _) => { if (item.IsUrl) LaunchUrl(item.TargetPath); else LaunchPath(item.TargetPath, item.Arguments, item); };
        ctx.Items.Add(openItem);

        if (!item.IsFolder && !item.IsUrl)
        {
            var runAdminItem = new MenuItem { Header = LocalizationService.T("Запустить от имени администратора", "Run as administrator") };
            runAdminItem.Click += (_, _) => LaunchAsAdmin(item.TargetPath, item.Arguments);
            ctx.Items.Add(runAdminItem);
        }

        var revealItem = new MenuItem { Header = LocalizationService.T("Показать в проводнике", "Show in Explorer") };
        revealItem.Click += (_, _) => RevealInExplorer(item.TargetPath);
        ctx.Items.Add(revealItem);

        if (!isLiveFolderItem)
        {
            if (_config.Groups.Count > 1)
            {
                var moveMenu = new MenuItem { Header = LocalizationService.T("Переместить в группу", "Move to group") };
                foreach (var target in _config.Groups.Where(g => g != group && string.IsNullOrWhiteSpace(g.LinkedFolderPath)))
                {
                    var mi = new MenuItem { Header = target.Name };
                    mi.Click += (_, _) =>
                    {
                        group.Items.Remove(item);
                        target.Items.Add(item);
                        ConfigService.Save(_config);
                        RebuildGroups();
                    };
                    moveMenu.Items.Add(mi);
                }
                if (moveMenu.Items.Count > 0)
                    ctx.Items.Add(moveMenu);
            }

            ctx.Items.Add(new Separator());
            var removeItem = new MenuItem { Header = LocalizationService.T("Удалить из группы", "Remove from group") };
            removeItem.Click += (_, _) =>
            {
                DeleteManagedShortcutIfOwned(item.TargetPath);
                group.Items.Remove(item);
                ConfigService.Save(_config);
                RebuildGroups();
            };
            ctx.Items.Add(removeItem);
        }

        ctx.Opened += (_, _) => _isDialogOpen = true;
        ctx.Closed += (_, _) => { _isDialogOpen = false; ScheduleHideIfNeeded(); };
        btn.ContextMenu = ctx;

        return btn;
    }

    private ContextMenu BuildGroupContextMenu(ShortcutGroup group, int index, Grid titleHost, TextBlock nameText)
    {
        var menu = new ContextMenu();

        var renameItem = new MenuItem { Header = LocalizationService.T("Переименовать", "Rename") };
        renameItem.Click += (_, _) => StartInlineRename(titleHost, nameText, group);
        menu.Items.Add(renameItem);

        if (string.IsNullOrWhiteSpace(group.LinkedFolderPath))
        {
            var addItem = new MenuItem { Header = LocalizationService.T("Добавить приложение / папку...", "Add app / folder...") };
            addItem.Click += (_, _) => OpenAppPickerForGroup(group);
            menu.Items.Add(addItem);

            var addUrlItem = new MenuItem { Header = LocalizationService.T("Добавить сайт (URL)...", "Add website (URL)...") };
            addUrlItem.Click += async (_, _) =>
            {
                string? rawUrl = PromptText(LocalizationService.T("Добавить сайт", "Add website"), LocalizationService.T("Адрес сайта (например, github.com):", "Website URL (e.g., github.com):"), string.Empty);
                if (string.IsNullOrWhiteSpace(rawUrl)) return;
                string fullUrl = rawUrl.Trim().Contains("://", StringComparison.Ordinal) ? rawUrl.Trim() : "https://" + rawUrl.Trim();
                string defaultName = Uri.TryCreate(fullUrl, UriKind.Absolute, out var u) ? u.Host.Replace("www.", "") : fullUrl;
                var urlItem = new ShortcutItem
                {
                    Name = defaultName,
                    TargetPath = fullUrl,
                    IsUrl = true,
                    IconKey = "globe"
                };
                group.Items.Add(urlItem);
                group.IsExpanded = true;
                ConfigService.Save(_config);
                RebuildGroups();

                string? cached = await FaviconService.DownloadAndCacheAsync(fullUrl);
                if (!string.IsNullOrWhiteSpace(cached))
                {
                    urlItem.CustomIconPath = cached;
                    ConfigService.Save(_config);
                    RebuildGroups();
                }
            };
            menu.Items.Add(addUrlItem);

            var linkItem = new MenuItem { Header = LocalizationService.T("Привязать папку (live-синхронизация)...", "Link folder (live sync)...") };
            linkItem.Click += (_, _) =>
            {
                _isDialogOpen = true;
                try
                {
                    var dlg = new OpenFolderDialog { Title = LocalizationService.T("Выберите папку для live-синхронизации", "Select a folder for live sync") };
                    if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
                    {
                        group.LinkedFolderPath = dlg.FolderName;
                        group.Name = Path.GetFileName(dlg.FolderName.TrimEnd('\\'));
                        ConfigService.Save(_config);
                        RebuildWatchers();
                        RebuildGroups();
                    }
                }
                finally { _isDialogOpen = false; ScheduleHideIfNeeded(); }
            };
            menu.Items.Add(linkItem);
        }
        else
        {
            var unlinkItem = new MenuItem { Header = LocalizationService.T("Отвязать папку", "Unlink folder") };
            unlinkItem.Click += (_, _) =>
            {
                group.LinkedFolderPath = null;
                ConfigService.Save(_config);
                RebuildWatchers();
                RebuildGroups();
            };
            menu.Items.Add(unlinkItem);
        }

        if (index > 0)
        {
            var upItem = new MenuItem { Header = LocalizationService.T("Переместить вверх ▲", "Move up ▲") };
            upItem.Click += (_, _) =>
            {
                (_config.Groups[index - 1], _config.Groups[index]) = (_config.Groups[index], _config.Groups[index - 1]);
                ConfigService.Save(_config);
                RebuildGroups();
            };
            menu.Items.Add(upItem);
        }

        if (index < _config.Groups.Count - 1)
        {
            var downItem = new MenuItem { Header = LocalizationService.T("Переместить вниз ▼", "Move down ▼") };
            downItem.Click += (_, _) =>
            {
                (_config.Groups[index + 1], _config.Groups[index]) = (_config.Groups[index], _config.Groups[index + 1]);
                ConfigService.Save(_config);
                RebuildGroups();
            };
            menu.Items.Add(downItem);
        }

        menu.Items.Add(new Separator());
        var deleteItem = new MenuItem { Header = LocalizationService.T("Удалить группу", "Delete group") };
        deleteItem.Click += (_, _) =>
        {
            _config.Groups.Remove(group);
            ConfigService.Save(_config);
            RebuildWatchers();
            RebuildGroups();
        };
        menu.Items.Add(deleteItem);

        menu.Opened += (_, _) => _isDialogOpen = true;
        menu.Closed += (_, _) => { _isDialogOpen = false; ScheduleHideIfNeeded(); };
        return menu;
    }

    private void OpenAppPickerForGroup(ShortcutGroup group)
    {
        _isDialogOpen = true;
        try
        {
            var picker = new AppPickerWindow();
            if (picker.ShowDialog() == true)
            {
                foreach (var item in picker.SelectedItems)
                {
                    if (!item.IsFolder)
                        item.TargetPath = PreserveShortcutIfNeeded(item.TargetPath);
                    if (!group.Items.Exists(x => string.Equals(x.Name, item.Name, StringComparison.OrdinalIgnoreCase)))
                        group.Items.Add(item);
                }
                group.IsExpanded = true;
                ConfigService.Save(_config);
                RebuildGroups();
            }
        }
        finally { _isDialogOpen = false; ScheduleHideIfNeeded(); }
    }

    private static readonly string ManagedShortcutsDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "EdgeDock", "shortcuts");

    private static string PreserveShortcutIfNeeded(string originalPath)
    {
        try
        {
            string ext = Path.GetExtension(originalPath);
            if (!string.Equals(ext, ".lnk", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(ext, ".url", StringComparison.OrdinalIgnoreCase))
                return originalPath;

            if (!File.Exists(originalPath))
                return originalPath;

            if (originalPath.StartsWith(ManagedShortcutsDir, StringComparison.OrdinalIgnoreCase))
                return originalPath;

            Directory.CreateDirectory(ManagedShortcutsDir);
            string baseName = Path.GetFileNameWithoutExtension(originalPath);
            string safeBase = string.Concat(baseName.Split(Path.GetInvalidFileNameChars()));
            if (string.IsNullOrWhiteSpace(safeBase)) safeBase = "shortcut";

            string dest = Path.Combine(ManagedShortcutsDir, $"{safeBase}_{Guid.NewGuid().ToString("N")[..6]}{ext}");
            File.Copy(originalPath, dest, overwrite: true);
            return dest;
        }
        catch
        {
            return originalPath;
        }
    }

    private static void DeleteManagedShortcutIfOwned(string path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path) &&
                path.StartsWith(ManagedShortcutsDir, StringComparison.OrdinalIgnoreCase) &&
                File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch { }
    }

    private static string? TryFindShortcutFallback(string missingPath)
    {
        string fileName = Path.GetFileName(missingPath);
        if (string.IsNullOrWhiteSpace(fileName)) return null;

        string[] searchRoots =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs)
        };

        foreach (string dir in searchRoots)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
            try
            {
                string direct = Path.Combine(dir, fileName);
                if (File.Exists(direct)) return direct;

                string? found = Directory.EnumerateFiles(dir, fileName, SearchOption.AllDirectories).FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(found)) return found;
            }
            catch { }
        }
        return null;
    }

    private void LaunchPath(string path, string arguments = "", ShortcutItem? ownerItem = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return;

        bool isDir = Directory.Exists(path);
        if (!isDir && !File.Exists(path))
        {
            string? recovered = TryFindShortcutFallback(path);
            if (!string.IsNullOrWhiteSpace(recovered))
            {
                string preserved = PreserveShortcutIfNeeded(recovered);
                path = preserved;
                if (ownerItem is not null)
                {
                    ownerItem.TargetPath = preserved;
                    ConfigService.Save(_config);
                }
            }
            else
            {
                MessageBox.Show(LocalizationService.T($"Файл или ярлык не найден:\n{path}\n\nУдалите его из панели или добавьте заново.", $"File or shortcut not found:\n{path}\n\nRemove it from the panel or add it again."), "EdgeDock", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        string workDir = isDir ? path : (Path.GetDirectoryName(path) ?? string.Empty);

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                Arguments = arguments ?? string.Empty,
                WorkingDirectory = workDir,
                UseShellExecute = true
            });
        }
        catch (Exception firstEx)
        {
            // Для ярлыков (.lnk / .url) с рабочего стола запускаем через explorer.exe — как при двойном клике
            string ext = Path.GetExtension(path);
            if (string.Equals(ext, ".lnk", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(ext, ".url", StringComparison.OrdinalIgnoreCase) ||
                isDir)
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"\"{path}\"",
                        UseShellExecute = true
                    });
                    return;
                }
                catch { }
            }

            MessageBox.Show(LocalizationService.T($"Не удалось открыть:\n{firstEx.Message}", $"Failed to open:\n{firstEx.Message}"), "EdgeDock", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RevealInExplorer(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{path}\"",
                UseShellExecute = true
            });
        }
        catch { }
    }


    private void LaunchAsAdmin(string path, string arguments = "")
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                Arguments = arguments ?? string.Empty,
                WorkingDirectory = Path.GetDirectoryName(path) ?? string.Empty,
                Verb = "runas",
                UseShellExecute = true
            });
        }
        catch { }
    }

    private void AddGroup_Click(object sender, RoutedEventArgs e)
    {
        int num = _config.Groups.Count + 1;
        var newGroup = new ShortcutGroup
        {
            Name = LocalizationService.T($"Группа {num}", $"Group {num}"),
            IconKey = "folder",
            IsExpanded = true
        };
        _config.Groups.Add(newGroup);
        _pendingRenameGroupId = newGroup.Id;
        ConfigService.Save(_config);
        RebuildGroups();
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => _openSettings();

    private void Hide_Click(object sender, RoutedEventArgs e)
    {
        HidePanel(force: true);
    }

    private void Window_DragEnter(object sender, DragEventArgs e)
    {
        _isDraggingOver = true;
        _hideTimer.Stop();
    }

    private void Window_DragLeave(object sender, DragEventArgs e)
    {
        if (!Win11Interop.IsCursorInsideWindow(this, marginPx: 2))
        {
            _isDraggingOver = false;
            ScheduleHideIfNeeded();
        }
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        _isDraggingOver = true;
        _hideTimer.Stop();
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        _isDraggingOver = false;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return;

        var target = _config.Groups.FirstOrDefault(g => string.IsNullOrWhiteSpace(g.LinkedFolderPath));
        if (target is null)
        {
            target = new ShortcutGroup { Name = LocalizationService.T("Общее", "General"), IconKey = "folder", IsExpanded = true };
            _config.Groups.Add(target);
        }

        AddDroppedPaths(target, paths);
        e.Handled = true;
    }

    private void GroupCard_DragOver(object sender, DragEventArgs e)
    {
        _isDraggingOver = true;
        _hideTimer.Stop();

        if (sender is Border border && border.Tag is ShortcutGroup g)
        {
            if (e.Data.GetDataPresent(InternalGroupDragFormat) && _draggedGroup is not null && _draggedGroup != g)
            {
                e.Effects = DragDropEffects.Move;
                if (!ReferenceEquals(border.BorderBrush, _accentBrush))
                    border.BorderBrush = _accentBrush;
            }
            else if (!string.IsNullOrWhiteSpace(g.LinkedFolderPath))
            {
                e.Effects = DragDropEffects.None;
            }
            else if (e.Data.GetDataPresent(InternalDragFormat) && _draggedItem is not null && _draggedFromGroup != g)
            {
                e.Effects = DragDropEffects.Move;
                if (!ReferenceEquals(border.BorderBrush, _accentBrush))
                    border.BorderBrush = _accentBrush;
            }
            else if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Link;
                if (!ReferenceEquals(border.BorderBrush, _accentBrush))
                    border.BorderBrush = _accentBrush;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void GroupCard_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is Border border)
        {
            // Не сбрасываем рамку при переходе курсора на дочерние кнопки/иконки внутри той же группы
            Point pos = e.GetPosition(border);
            if (pos.X <= 0 || pos.Y <= 0 || pos.X >= border.ActualWidth || pos.Y >= border.ActualHeight)
                border.BorderBrush = Brushes.Transparent;
        }
    }

    private void GroupCard_Drop(object sender, DragEventArgs e)
    {
        _isDraggingOver = false;
        if (sender is not Border border || border.Tag is not ShortcutGroup group) return;
        border.BorderBrush = Brushes.Transparent;

        // Перетаскивание самой группы мышью
        if (e.Data.GetDataPresent(InternalGroupDragFormat) && _draggedGroup is not null && _draggedGroup != group)
        {
            int fromIdx = _config.Groups.IndexOf(_draggedGroup);
            int toIdx = _config.Groups.IndexOf(group);
            if (fromIdx >= 0 && toIdx >= 0 && fromIdx != toIdx)
            {
                var moved = _config.Groups[fromIdx];
                _config.Groups.RemoveAt(fromIdx);
                _config.Groups.Insert(toIdx, moved);
                ConfigService.Save(_config);
                RebuildGroups();
            }
            _draggedGroup = null;
            e.Handled = true;
            return;
        }

        if (!string.IsNullOrWhiteSpace(group.LinkedFolderPath)) return;

        // Перенос ярлыка между группами внутри панели
        if (e.Data.GetDataPresent(InternalDragFormat) && _draggedItem is not null && _draggedFromGroup is not null)
        {
            if (_draggedFromGroup != group)
            {
                _draggedFromGroup.Items.Remove(_draggedItem);
                if (!group.Items.Exists(x => string.Equals(x.TargetPath, _draggedItem.TargetPath, StringComparison.OrdinalIgnoreCase)))
                    group.Items.Add(_draggedItem);

                group.IsExpanded = true;
                ConfigService.Save(_config);
                RebuildGroups();
            }
            _draggedItem = null;
            _draggedFromGroup = null;
            e.Handled = true;
            return;
        }

        // Внешний Drag & Drop файлов и папок с рабочего стола / проводника
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return;

        AddDroppedPaths(group, paths);
        e.Handled = true;
    }

    private void AddDroppedPaths(ShortcutGroup group, string[] paths)
    {
        foreach (string path in paths)
        {
            bool isDir = Directory.Exists(path);
            if (!isDir && !File.Exists(path)) continue;

            string name = isDir ? Path.GetFileName(path.TrimEnd('\\')) : Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrWhiteSpace(name)) name = path;

            string storedPath = isDir ? path : PreserveShortcutIfNeeded(path);
            if (!group.Items.Exists(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase) && x.IsFolder == isDir))
            {
                group.Items.Add(new ShortcutItem
                {
                    Name = name,
                    TargetPath = storedPath,
                    IsFolder = isDir,
                    IconKey = isDir ? "folder" : "default"
                });
            }
        }

        group.IsExpanded = true;
        ConfigService.Save(_config);
        RebuildGroups();
    }

    public void ShutdownCleanly()
    {
        _hideTimer.Stop();
        _autoHideWatchdogTimer.Stop();
        _statusTimer.Stop();
        _watcherDebounceTimer.Stop();
        _themeChangeDebounceTimer.Stop();
        _fullscreenMonitorTimer.Stop();
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WindowProc);
            _hwndSource = null;
        }
        DisposeWatchers();
        _allowClose = true;
        Close();
    }

    private void ThisPc_MouseEnter(object sender, MouseEventArgs e)
    {
        ThisPcBorder.Background = _cardHover;
    }

    private void ThisPc_MouseLeave(object sender, MouseEventArgs e)
    {
        ThisPcBorder.Background = _isDark
            ? new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF))
            : new SolidColorBrush(Color.FromArgb(0x14, 0x00, 0x00, 0x00));
    }

    private void ThisPc_LeftClick(object sender, MouseButtonEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "shell:MyComputerFolder") { UseShellExecute = true });
        }
        catch { }
    }


    private void UpdateTrashBadge()
    {
        if (TrashText is null || TrashDropBorder is null) return;
        long count = Win11Interop.GetRecycleBinItemCount();
        TrashText.Text = count > 0 ? LocalizationService.T($"Корзина ({count})", $"Trash ({count})") : LocalizationService.T("Корзина", "Trash");
        TrashDropBorder.Background = count > 0
            ? new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0x6B, 0x6B))
            : new SolidColorBrush(Color.FromArgb(0x16, 0xFF, 0x6B, 0x6B));
    }

    private void TrashMenu_Opened(object sender, RoutedEventArgs e)
    {
        _isDialogOpen = true;
        _hideTimer.Stop();
    }

    private void TrashMenu_Closed(object sender, RoutedEventArgs e)
    {
        _isDialogOpen = false;
        if (!_config.IsPinned && !_isSettingsPreviewActive && !IsMouseOver)
            _hideTimer.Start();
    }

    private void Trash_DragOver(object sender, DragEventArgs e)
    {
        _isDraggingOver = true;
        _hideTimer.Stop();
        if (e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(InternalDragFormat))
        {
            e.Effects = e.Data.GetDataPresent(InternalDragFormat) ? DragDropEffects.Move : DragDropEffects.Link;
            TrashDropBorder.Background = new SolidColorBrush(Color.FromArgb(0x48, 0xFF, 0x5A, 0x5A));
            TrashDropBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B));
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void Trash_DragLeave(object sender, DragEventArgs e)
    {
        TrashDropBorder.Background = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0x6B, 0x6B));
        TrashDropBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x36, 0xFF, 0x6B, 0x6B));
    }

    private void Trash_Drop(object sender, DragEventArgs e)
    {
        _isDraggingOver = false;
        Trash_DragLeave(sender, e);

        // Удаление ярлыка прямо с панели EdgeDock
        if (e.Data.GetDataPresent(InternalDragFormat) && _draggedItem is not null && _draggedFromGroup is not null)
        {
            DeleteManagedShortcutIfOwned(_draggedItem.TargetPath);
            _draggedFromGroup.Items.Remove(_draggedItem);
            _draggedItem = null;
            _draggedFromGroup = null;
            ConfigService.Save(_config);
            RebuildGroups();
            e.Handled = true;
            return;
        }

        // Отправка перетащенных файлов / папок в корзину Windows
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            foreach (string path in paths)
            {
                if (File.Exists(path) || Directory.Exists(path))
                    Win11Interop.SendToRecycleBin(path);
            }
            UpdateTrashBadge();
            e.Handled = true;
        }
    }

    private void Trash_LeftClick(object sender, MouseButtonEventArgs e) => TrashOpen_Click(sender, e);

    private void TrashOpen_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true });
        }
        catch { }
    }

    private async void TrashEmpty_Click(object sender, RoutedEventArgs e)
    {
        _isDialogOpen = true;
        _hideTimer.Stop();
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            await System.Threading.Tasks.Task.Run(() => Win11Interop.EmptyRecycleBin(hwnd));
        }
        finally
        {
            _isDialogOpen = false;
            UpdateTrashBadge();
            ScheduleHideIfNeeded();
        }
    }
}
