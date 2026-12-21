using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using EdgeDock.Models;
using EdgeDock.Services;
using Microsoft.Win32;

namespace EdgeDock.Views;

public partial class AppPickerWindow : Window
{
    public sealed class SelectableApp
    {
        public string Name { get; init; } = string.Empty;
        public string TargetPath { get; init; } = string.Empty;
        public string Source { get; init; } = string.Empty;
        public bool IsSelected { get; set; }
    }

    private readonly CancellationTokenSource _cts = new();
    private List<SelectableApp> _allApps = new();

    public List<ShortcutItem> SelectedItems { get; } = new();

    public AppPickerWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Win11Interop.ApplyWindows11Style(this, isDark: true, useAcrylic: false);
        Loaded += async (_, _) => await LoadAppsAsync();
        Closed += (_, _) =>
        {
            _cts.Cancel();
            _cts.Dispose();
        };
    }

    private async System.Threading.Tasks.Task LoadAppsAsync()
    {
        try
        {
            var found = await InstalledAppsService.ScanAsync(_cts.Token);
            if (_cts.IsCancellationRequested) return;

            _allApps = found.Select(a => new SelectableApp
            {
                Name = a.Name,
                TargetPath = a.TargetPath,
                Source = a.Source
            }).ToList();

            ApplyFilter(SearchBox.Text);
            StatusText.Visibility = _allApps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_allApps.Count == 0)
                StatusText.Text = "Приложения не найдены.";
        }
        catch
        {
            if (!_cts.IsCancellationRequested)
                StatusText.Text = "Не удалось просканировать приложения.";
        }
    }

    private void ApplyFilter(string query)
    {
        string q = (query ?? string.Empty).Trim();
        var filtered = string.IsNullOrEmpty(q)
            ? _allApps
            : _allApps.Where(a => a.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();

        AppsList.ItemsSource = filtered;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ApplyFilter(SearchBox.Text);
    }

    private void PickFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите приложение или ярлык",
            Filter = "Приложения и ярлыки (*.exe;*.lnk;*.url)|*.exe;*.lnk;*.url|Все файлы (*.*)|*.*",
            Multiselect = true
        };

        if (dialog.ShowDialog(this) == true)
        {
            foreach (string file in dialog.FileNames)
            {
                SelectedItems.Add(new ShortcutItem
                {
                    Name = Path.GetFileNameWithoutExtension(file),
                    TargetPath = file,
                    IsFolder = false
                });
            }
            DialogResult = true;
            Close();
        }
    }

    private void PickFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Выберите папку для быстрого доступа"
        };

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            string folderName = Path.GetFileName(dialog.FolderName.TrimEnd('\\'));
            if (string.IsNullOrWhiteSpace(folderName)) folderName = dialog.FolderName;

            SelectedItems.Add(new ShortcutItem
            {
                Name = folderName,
                TargetPath = dialog.FolderName,
                IsFolder = true,
                IconKey = "folder"
            });
            DialogResult = true;
            Close();
        }
    }

    private void AddSelected_Click(object sender, RoutedEventArgs e)
    {
        foreach (var app in _allApps.Where(a => a.IsSelected))
        {
            SelectedItems.Add(new ShortcutItem
            {
                Name = app.Name,
                TargetPath = app.TargetPath,
                IsFolder = false
            });
        }

        DialogResult = SelectedItems.Count > 0;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
