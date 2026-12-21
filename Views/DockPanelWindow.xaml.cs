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
    private const int WM_SETTINGCHANGE = 0x001A;
    private const int WM_THEMECHANGED = 0x031A;
    private const int WM_DWMCOLORIZATIONCOLORCHANGED = 0x0320;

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
    private Point _dragStartPoint;
    private ShortcutItem? _draggedItem;
    private ShortcutGroup? _draggedFromGroup;

    public event Action? PanelShown;
    public event Action? PanelHidden;

    public DockPanelWindow(AppConfig config, Action openSettings, Action exitApp)
    {
        InitializeComponent();
        _config = config;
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
        bool fullscreenActive = Win11Interop.IsFullscreenAppActive();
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
            RootBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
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
        UpdatePinVisual();

        _currentBaseColor = baseColor;
        Win11Interop.ApplyGlassBackdrop(this, _config.GlassStyle, _currentBaseColor, _config.Opacity, _isDark);
        PositionPanel();
        RebuildWatchers();
        RebuildGroups();
    }

    private void UpdatePinVisual()
    {
        PinBtn.Background = _config.IsPinned
            ? new SolidColorBrush(Color.FromArgb(0x45, _accentColor.R, _accentColor.G, _accentColor.B))
            : new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
        PinBtn.ToolTip = _config.IsPinned
            ? "Закреплено (поверх обычных окон, прячется за полноэкранными играми)"
            : "Закрепить панель на рабочем столе";
    }

    private void PositionPanel()
    {
        var workArea = SystemParameters.WorkArea;
        Width = Math.Clamp(_config.PanelWidth, 240, 520);
        Height = Math.Min(workArea.Height - 24, Math.Max(420, workArea.Height * 0.88));
        Top = workArea.Top + (workArea.Height - Height) / 2.0;
        Left = _config.Edge == DockEdge.Left ? workArea.Left : workArea.Right - Width;
    }

    private bool _isHiding;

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
        UpdateWatchdogState();
        PanelShown?.Invoke();
    }

    public void HidePanel()
    {
        if (!IsVisible || _isSettingsPreviewActive || _isHiding) return;
        _isHiding = true;

        double offset = _config.Edge == DockEdge.Left ? -28 : 28;
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var fade = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (_isHiding && !_isSettingsPreviewActive)
            {
                _isHiding = false;
                Hide();
                _autoHideWatchdogTimer.Stop();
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

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchQuery = (SearchBox.Text ?? string.Empty).Trim();
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(_searchQuery) ? Visibility.Visible : Visibility.Collapsed;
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
        AddLayoutOption(menu, "Сетка", LayoutTheme.Grid);
        AddLayoutOption(menu, "Список", LayoutTheme.List);
        AddLayoutOption(menu, "Компактный (только иконки)", LayoutTheme.Compact);
        AddLayoutOption(menu, "Плитки Windows 11", LayoutTheme.Tiles);
        menu.Items.Add(new Separator());

        var settingsItem = new MenuItem { Header = "Настройки..." };
        settingsItem.Click += (_, _) => _openSettings();
        menu.Items.Add(settingsItem);

        var exitItem = new MenuItem { Header = "Выйти из EdgeDock" };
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

    private void RebuildGroups()
    {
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
                AllowDrop = string.IsNullOrWhiteSpace(group.LinkedFolderPath),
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
                ToolTip = "Сменить иконку группы",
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
                    ? "Добавить приложение или папку"
                    : "Открыть привязанную папку"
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

            if (group.IsExpanded || !string.IsNullOrEmpty(_searchQuery))
            {
                Panel itemsPanel = _config.Layout switch
                {
                    LayoutTheme.List => new StackPanel(),
                    _ => new WrapPanel { Orientation = Orientation.Horizontal }
                };

                if (items.Count == 0)
                {
                    itemsPanel.Children.Add(new TextBlock
                    {
                        Text = string.IsNullOrWhiteSpace(group.LinkedFolderPath)
                            ? "Пусто — перетащите сюда или нажмите +"
                            : "Папка пуста",
                        FontSize = 10.5,
                        Foreground = _secondaryText,
                        Margin = new Thickness(6, 4, 6, 4)
                    });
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
                ToolTip = opt.Label,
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
            Source = IconExtractorService.GetIcon(item.TargetPath, item.IsFolder),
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
                btn.Width = iconPx + 12;
                btn.Height = iconPx + 12;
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
                double minTileW = Math.Max(66, iconPx * 1.45 + 34);
                int tileCols = Math.Max(2, (int)Math.Floor(availableW / minTileW));
                double tileW = Math.Floor((availableW - tileCols * 4) / tileCols);
                double tileH = Math.Max(46, iconPx + 26 + labelFontSize);
                btn.Width = tileW;
                btn.Height = tileH;
                var tileStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                tileStack.Children.Add(iconImg);
                tileStack.Children.Add(new TextBlock
                {
                    Text = item.Name,
                    Foreground = _primaryText,
                    FontSize = labelFontSize,
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(0, 3, 0, 0),
                    MaxWidth = Math.Max(36, tileW - 10),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                btn.Content = tileStack;
                break;

            default: // Grid
                double minCellW = Math.Max(50, iconPx + 26);
                int gridCols = Math.Max(2, (int)Math.Floor(availableW / minCellW));
                double cellW = Math.Floor((availableW - gridCols * 4) / gridCols);
                double cellH = Math.Max(42, iconPx + 20 + labelFontSize);
                btn.Width = cellW;
                btn.Height = cellH;
                var gridStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                gridStack.Children.Add(iconImg);
                gridStack.Children.Add(new TextBlock
                {
                    Text = item.Name,
                    Foreground = _primaryText,
                    FontSize = labelFontSize,
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(0, 3, 0, 0),
                    MaxWidth = Math.Max(32, cellW - 8),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                btn.Content = gridStack;
                break;
        }

        btn.MouseEnter += (_, _) => btn.Background = _cardHover;
        btn.MouseLeave += (_, _) => btn.Background = _config.Layout == LayoutTheme.Tiles ? _cardHover : Brushes.Transparent;
        btn.Click += (_, _) => LaunchPath(item.TargetPath, item.Arguments, item);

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
        var openItem = new MenuItem { Header = "Открыть" };
        openItem.Click += (_, _) => LaunchPath(item.TargetPath, item.Arguments, item);
        ctx.Items.Add(openItem);

        var revealItem = new MenuItem { Header = "Показать в проводнике" };
        revealItem.Click += (_, _) => RevealInExplorer(item.TargetPath);
        ctx.Items.Add(revealItem);

        if (!isLiveFolderItem)
        {
            if (_config.Groups.Count > 1)
            {
                var moveMenu = new MenuItem { Header = "Переместить в группу" };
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
            var removeItem = new MenuItem { Header = "Удалить из группы" };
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

        var renameItem = new MenuItem { Header = "Переименовать" };
        renameItem.Click += (_, _) => StartInlineRename(titleHost, nameText, group);
        menu.Items.Add(renameItem);

        if (string.IsNullOrWhiteSpace(group.LinkedFolderPath))
        {
            var addItem = new MenuItem { Header = "Добавить приложение / папку..." };
            addItem.Click += (_, _) => OpenAppPickerForGroup(group);
            menu.Items.Add(addItem);

            var linkItem = new MenuItem { Header = "Привязать папку (live-синхронизация)..." };
            linkItem.Click += (_, _) =>
            {
                _isDialogOpen = true;
                try
                {
                    var dlg = new OpenFolderDialog { Title = "Выберите папку для live-синхронизации" };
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
            var unlinkItem = new MenuItem { Header = "Отвязать папку" };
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
            var upItem = new MenuItem { Header = "Переместить вверх ▲" };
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
            var downItem = new MenuItem { Header = "Переместить вниз ▼" };
            downItem.Click += (_, _) =>
            {
                (_config.Groups[index + 1], _config.Groups[index]) = (_config.Groups[index], _config.Groups[index + 1]);
                ConfigService.Save(_config);
                RebuildGroups();
            };
            menu.Items.Add(downItem);
        }

        menu.Items.Add(new Separator());
        var deleteItem = new MenuItem { Header = "Удалить группу" };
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
                MessageBox.Show($"Файл или ярлык не найден:\n{path}\n\nУдалите его из панели или добавьте заново.", "EdgeDock", MessageBoxButton.OK, MessageBoxImage.Warning);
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

            MessageBox.Show($"Не удалось открыть:\n{firstEx.Message}", "EdgeDock", MessageBoxButton.OK, MessageBoxImage.Warning);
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

    private void AddGroup_Click(object sender, RoutedEventArgs e)
    {
        int num = _config.Groups.Count + 1;
        _config.Groups.Add(new ShortcutGroup
        {
            Name = $"Группа {num}",
            IconKey = "folder",
            IsExpanded = true
        });
        ConfigService.Save(_config);
        RebuildGroups();
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => _openSettings();

    private void Hide_Click(object sender, RoutedEventArgs e)
    {
        if (!_isSettingsPreviewActive)
            HidePanel();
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
            target = new ShortcutGroup { Name = "Общее", IconKey = "folder", IsExpanded = true };
            _config.Groups.Add(target);
        }

        AddDroppedPaths(target, paths);
        e.Handled = true;
    }

    private void GroupCard_DragOver(object sender, DragEventArgs e)
    {
        _isDraggingOver = true;
        _hideTimer.Stop();

        if (sender is Border border && border.Tag is ShortcutGroup g && string.IsNullOrWhiteSpace(g.LinkedFolderPath))
        {
            if (e.Data.GetDataPresent(InternalDragFormat) && _draggedItem is not null && _draggedFromGroup != g)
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
            if (!_config.IsPinned && !_isSettingsPreviewActive && !IsMouseOver)
                _hideTimer.Start();
        }
    }
}
