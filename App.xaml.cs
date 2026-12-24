using System.Threading;
using System.Windows;
using EdgeDock.Models;
using EdgeDock.Services;
using EdgeDock.Views;

namespace EdgeDock;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private TrayIconService? _trayIcon;
    private GlobalHotkeyService? _hotkeyService;
    private EdgeTriggerWindow? _triggerWindow;
    private DockPanelWindow? _dockWindow;
    private SettingsWindow? _settingsWindow;
    private AppConfig _config = new();
    private bool _isShuttingDown;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, "EdgeDock_SingleInstance_Mutex_Win11", out bool isNewInstance);
        if (!isNewInstance)
        {
            Shutdown(0);
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            System.Diagnostics.Debug.WriteLine($"Unhandled UI exception: {args.Exception}");
        };

        _config = ConfigService.Load();
        LocalizationService.Apply(_config.Language);

        _dockWindow = new DockPanelWindow(_config, OpenSettings, ExitApplication);
        _triggerWindow = new EdgeTriggerWindow(_config, () => _dockWindow.ShowPanel());

        _dockWindow.PanelHidden += () => _triggerWindow?.SetTriggerVisible(true);
        _dockWindow.PanelShown += () => _triggerWindow?.SetTriggerVisible(false);

        _hotkeyService = new GlobalHotkeyService(() =>
        {
            if (_dockWindow is null) return;
            if (_dockWindow.IsVisible && !_config.IsPinned)
                _dockWindow.HidePanel();
            else
                _dockWindow.ShowPanel();
        });
        _hotkeyService.SetEnabled(_config.EnableGlobalHotkey);

        _trayIcon = new TrayIconService(
            onOpen: () => _dockWindow?.ShowPanel(),
            onSettings: OpenSettings,
            onExit: ExitApplication);

        _triggerWindow.Show();
        _triggerWindow.UpdatePosition();
        _dockWindow.ApplyConfig(_config);

        if (e.Args.Length == 0 || !string.Equals(e.Args[0], "--minimized", StringComparison.OrdinalIgnoreCase))
        {
            _dockWindow.ShowPanel();
        }
    }

    private void OpenSettings()
    {
        if (_isShuttingDown) return;

        if (_settingsWindow is { IsLoaded: true })
        {
            _dockWindow?.SetSettingsPreviewActive(true);
            _settingsWindow.Activate();
            return;
        }

        try
        {
            var win = new SettingsWindow(
                currentConfig: _config,
                onApplyAndSave: updated =>
                {
                    _config = updated;
                    LocalizationService.Apply(_config.Language);
                    ConfigService.Save(_config);
                    AutoStartService.SetEnabled(_config.StartWithWindows);
                    _hotkeyService?.SetEnabled(_config.EnableGlobalHotkey);
                    _trayIcon?.UpdateLanguage();
                    _triggerWindow?.UpdateConfig(_config);
                    _dockWindow?.ApplyConfig(_config);
                },
                onExitApp: ExitApplication);

            _settingsWindow = win;
            _settingsWindow.Closed += (_, _) =>
            {
                _settingsWindow = null;
                _triggerWindow?.SetPreviewMode(false);
                if (_dockWindow?.IsVisible == true) _triggerWindow?.SetTriggerVisible(false);
                _dockWindow?.SetSettingsPreviewActive(false);
            };

            _dockWindow?.SetSettingsPreviewActive(true);
            _triggerWindow?.SetPreviewMode(true);
            _settingsWindow.Show();
            _settingsWindow.Activate();
        }
        catch (Exception ex)
        {
            _settingsWindow = null;
            _triggerWindow?.SetPreviewMode(false);
            _dockWindow?.SetSettingsPreviewActive(false);
            MessageBox.Show(LocalizationService.T($"Не удалось открыть настройки:\n{ex.Message}", $"Failed to open Settings:\n{ex.Message}"), "EdgeDock", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    public void ExitApplication()
    {
        if (_isShuttingDown) return;
        _isShuttingDown = true;

        try { ConfigService.Save(_config); } catch { }

        _settingsWindow?.Close();
        _settingsWindow = null;

        _hotkeyService?.Dispose();
        _hotkeyService = null;

        _triggerWindow?.ShutdownCleanly();
        _triggerWindow = null;

        _dockWindow?.ShutdownCleanly();
        _dockWindow = null;

        _trayIcon?.Dispose();
        _trayIcon = null;

        IconExtractorService.ClearCache();

        try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;

        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (!_isShuttingDown)
        {
            _hotkeyService?.Dispose();
            _hotkeyService = null;
            _trayIcon?.Dispose();
            _trayIcon = null;
            IconExtractorService.ClearCache();
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;
        }
        base.OnExit(e);
    }
}
