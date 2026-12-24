using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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
        public string Category { get; init; } = "Программы";
        public ImageSource? Icon { get; set; }
        public bool IsSelected { get; set; }
    }

    private readonly CancellationTokenSource _cts = new();
    private List<SelectableApp> _allApps = new();
    private readonly string _allCategoryLabel = LocalizationService.T("Все", "All");
    private string _activeCategory = LocalizationService.T("Все", "All");

    public List<ShortcutItem> SelectedItems { get; } = new();

    public AppPickerWindow()
    {
        InitializeComponent();
        ApplyLocalization();
        SourceInitialized += (_, _) => Win11Interop.ApplyWindows11Style(this, isDark: true, useAcrylic: false);
        Loaded += async (_, _) => await LoadAppsAsync();
        Closed += (_, _) =>
        {
            _cts.Cancel();
            _cts.Dispose();
        };
    }

    private void ApplyLocalization()
    {
        Title = LocalizationService.T("Добавить приложения", "Add Applications");
        HeaderTitleText.Text = LocalizationService.T("Установленные приложения", "Installed Applications");
        SummaryText.Text = LocalizationService.T("Сканирование программ...", "Scanning applications...");
        SearchPlaceholder.Text = LocalizationService.T("Поиск по названию...", "Search by name...");
        PickFolderBtn.Content = LocalizationService.T("Папка...", "Folder...");
        StatusText.Text = LocalizationService.T("Сканирование установленных приложений...", "Scanning installed applications...");
        PickFileBtn.Content = LocalizationService.T("Выбрать файл (.exe / .lnk)...", "Browse file (.exe / .lnk)...");
        CancelBtn.Content = LocalizationService.T("Отмена", "Cancel");
        AddButton.Content = LocalizationService.T("Добавить", "Add");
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
                Category = a.Category,
                Icon = IconExtractorService.GetIcon(a.TargetPath, isFolder: false)
            }).ToList();

            BuildCategoryChips();
            ApplyFilter();

            StatusText.Visibility = _allApps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_allApps.Count == 0)
                StatusText.Text = LocalizationService.T("Приложения не найдены.", "No applications found.");
        }
        catch
        {
            if (!_cts.IsCancellationRequested)
                StatusText.Text = LocalizationService.T("Не удалось просканировать приложения.", "Failed to scan applications.");
        }
    }

    private void BuildCategoryChips()
    {
        CategoryPanel.Children.Clear();
        var cats = new List<string> { _allCategoryLabel };
        cats.AddRange(_allApps.Select(a => a.Category).Distinct().OrderBy(c => c));

        foreach (string cat in cats)
        {
            bool active = string.Equals(_activeCategory, cat, StringComparison.OrdinalIgnoreCase);
            var chip = new Button
            {
                Content = cat,
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 11.5,
                Cursor = System.Windows.Input.Cursors.Hand,
                Background = active
                    ? new SolidColorBrush(Color.FromRgb(0x60, 0xCD, 0xFF))
                    : new SolidColorBrush(Color.FromRgb(0x2C, 0x2C, 0x32)),
                Foreground = active
                    ? new SolidColorBrush(Color.FromRgb(0x11, 0x11, 0x11))
                    : Brushes.White,
                BorderThickness = new Thickness(0),
                Template = BuildChipTemplate()
            };
            chip.Click += (_, _) =>
            {
                _activeCategory = cat;
                BuildCategoryChips();
                ApplyFilter();
            };
            CategoryPanel.Children.Add(chip);
        }
    }

    private static ControlTemplate BuildChipTemplate()
    {
        var borderFactory = new FrameworkElementFactory(typeof(Border));
        borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(12));
        borderFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        borderFactory.SetValue(Border.PaddingProperty, new TemplateBindingExtension(PaddingProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        borderFactory.AppendChild(content);
        return new ControlTemplate(typeof(Button)) { VisualTree = borderFactory };
    }

    private void ApplyFilter()
    {
        string q = (SearchBox.Text ?? string.Empty).Trim();
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(q) ? Visibility.Visible : Visibility.Collapsed;
        ClearSearchBtn.Visibility = string.IsNullOrEmpty(q) ? Visibility.Collapsed : Visibility.Visible;

        IEnumerable<SelectableApp> query = _allApps;

        if (!string.Equals(_activeCategory, _allCategoryLabel, StringComparison.OrdinalIgnoreCase))
            query = query.Where(a => string.Equals(a.Category, _activeCategory, StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrEmpty(q))
            query = query.Where(a => a.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase));

        var filtered = query.ToList();
        AppsList.ItemsSource = filtered;
        UpdateSummary(filtered.Count);
    }

    private void UpdateSummary(int shownCount)
    {
        int selectedCount = _allApps.Count(a => a.IsSelected);
        SummaryText.Text = LocalizationService.T(
            $"Показано: {shownCount} из {_allApps.Count} • Выбрано: {selectedCount}",
            $"Showing: {shownCount} of {_allApps.Count} • Selected: {selectedCount}");
        AddButton.Content = selectedCount > 0
            ? LocalizationService.T($"Добавить ({selectedCount})", $"Add ({selectedCount})")
            : LocalizationService.T("Добавить", "Add");
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void ClearSearch_Click(object sender, RoutedEventArgs e) => SearchBox.Clear();

    private void AppCheck_Click(object sender, RoutedEventArgs e)
    {
        int shown = AppsList.Items.Count;
        UpdateSummary(shown);
    }

    private void PickFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = LocalizationService.T("Выберите приложение или ярлык", "Select an application or shortcut"),
            Filter = LocalizationService.T(
                "Приложения и ярлыки (*.exe;*.lnk;*.url)|*.exe;*.lnk;*.url|Все файлы (*.*)|*.*",
                "Apps & Shortcuts (*.exe;*.lnk;*.url)|*.exe;*.lnk;*.url|All files (*.*)|*.*"),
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
            Title = LocalizationService.T("Выберите папку для быстрого доступа", "Select a folder for quick access")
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
