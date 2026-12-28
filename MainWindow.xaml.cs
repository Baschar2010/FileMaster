using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using FileMaster.Models;
using FileMaster.Services;
using Microsoft.Win32;

namespace FileMaster;

public partial class MainWindow : Window
{
    private readonly SystemMonitorService _monitor = new();
    private readonly StartupManagerService _startupService = new();
    private readonly ProcessManagerService _processService = new();
    private readonly InstalledProgramsService _installedService = new();
    private readonly StorageManagerService _storageService = new();

    private readonly DispatcherTimer _liveTimer;
    private readonly DispatcherTimer _toastTimer;

    private List<StartupEntryItem> _startupEntries = new();
    private List<ManagedProcessItem> _allProcesses = new();
    private List<InstalledProgramItem> _installedPrograms = new();
    private List<StorageFileItem> _storageFiles = new();
    private List<StorageFolderItem> _storageFolders = new();

    private string _procFilter = "All";
    private string _autoFilter = "All";
    private string _unusedFilter = "All";
    private string _storageMode = "Large";
    private CancellationTokenSource? _storageCts;
    private bool _isBusyRefreshingProcesses;

    public MainWindow()
    {
        InitializeComponent();

        StorageRootBox.Text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        _liveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _liveTimer.Tick += (_, _) => UpdateLiveMetrics();

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _toastTimer.Tick += (_, _) =>
        {
            ToastBanner.Visibility = Visibility.Collapsed;
            _toastTimer.Stop();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.EnableDarkTitleBar(hwnd);
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        LoadStaticSystemInfo();
        UpdateRecycleBinBadge();

        // Load startup & installed programs asynchronously so window opens instantaneously
        await Task.Run(() =>
        {
            _startupEntries = _startupService.GetStartupEntries();
            _installedPrograms = _installedService.GetInstalledPrograms();
            _allProcesses = _processService.GetProcesses(_startupEntries);
        });

        ApplyStartupFilter();
        ApplyUnusedFilter();
        ApplyProcessFilter();
        UpdateLiveMetrics();

        _liveTimer.Start();
    }

    // ==================== NAVIGATION ====================

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || sender is not RadioButton rb || rb.Tag is not string tag)
            return;

        SwitchView(tag);
    }

    private void SwitchView(string tag)
    {
        UIElement target = ViewDashboard;
        string title = "Dashboard";
        string subtitle = "Echtzeit-Überblick über Systemleistung, Prozesse und Speicher";

        switch (tag)
        {
            case "Processes":
                target = ViewProcesses;
                title = "Hintergrundprogramme";
                subtitle = "Mehrstufige Sicherheitsklassifizierung (Kategorien A–D) und Prozesskontrolle";
                break;
            case "Autostart":
                target = ViewAutostart;
                title = "Autostart-Verwaltung";
                subtitle = "Alle Windows-Starteinträge sicher einsehen, deaktivieren oder wieder aktivieren";
                break;
            case "Unused":
                target = ViewUnused;
                title = "Unbenutzte Programme";
                subtitle = "Installierte Programme analysieren und sicher deinstallieren";
                break;
            case "Storage":
                target = ViewStorage;
                title = "Speicherverwaltung";
                subtitle = "Große Dateien, Duplikate, temporäre Dateien und Ordnergrößen analysieren";
                UpdateRecycleBinBadge();
                break;
            case "System":
                target = ViewSystem;
                title = "Systemübersicht";
                subtitle = "Hardware, Windows-Version, Laufwerke und aktuelle Auslastung";
                SysUptime.Text = SystemMonitorService.GetUptimeString();
                break;
        }

        ViewDashboard.Visibility = Visibility.Collapsed;
        ViewProcesses.Visibility = Visibility.Collapsed;
        ViewAutostart.Visibility = Visibility.Collapsed;
        ViewUnused.Visibility = Visibility.Collapsed;
        ViewStorage.Visibility = Visibility.Collapsed;
        ViewSystem.Visibility = Visibility.Collapsed;

        target.Visibility = Visibility.Visible;
        PageTitleText.Text = title;
        PageSubtitleText.Text = subtitle;

        AnimateViewIn(target);
    }

    private static void AnimateViewIn(UIElement element)
    {
        element.Opacity = 0;
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(210))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        element.BeginAnimation(OpacityProperty, fade);
    }

    private void JumpProcesses_Click(object sender, MouseButtonEventArgs e) => NavProcesses.IsChecked = true;
    private void JumpAutostart_Click(object sender, MouseButtonEventArgs e) => NavAutostart.IsChecked = true;
    private void JumpUnused_Click(object sender, MouseButtonEventArgs e) => NavUnused.IsChecked = true;
    private void JumpStorageBtn_Click(object sender, RoutedEventArgs e) => NavStorage.IsChecked = true;

    private void ShowToast(string message, bool isError = false)
    {
        ToastText.Text = message;
        ToastBanner.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(isError ? "#3B171D" : "#16283E"));
        ToastBanner.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(isError ? "#DC2626" : "#2563EB"));
        ToastBanner.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    // ==================== LIVE METRICS & DASHBOARD ====================

    private void UpdateLiveMetrics()
    {
        int activeAutostart = _startupEntries.Count(s => s.IsEnabled);
        int unusedCount = _installedPrograms.Count(p => p.IsLongUnused);
        var snap = _monitor.GetSnapshot(activeAutostart, unusedCount);

        // Sidebar footer
        SidebarCpuRamText.Text = $"CPU: {snap.CpuPercent:F0} % · RAM: {snap.RamPercent:F0} %";
        SidebarLoadText.Text = snap.LoadLevel;
        SidebarStatusDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(snap.LoadColor));

        // Dashboard KPIs
        DashCpuValue.Text = $"{snap.CpuPercent:F1} %";
        DashCpuBar.Value = snap.CpuPercent;
        DashCpuSub.Text = $"{Environment.ProcessorCount} logische Kerne aktiv";

        DashRamValue.Text = $"{snap.RamPercent:F1} %";
        DashRamBar.Value = snap.RamPercent;
        DashRamSub.Text = $"{FormatHelper.FormatBytes(snap.RamUsedBytes)} / {FormatHelper.FormatBytes(snap.RamTotalBytes)}";

        DashDiskFree.Text = FormatHelper.FormatBytes(snap.FreeDiskBytes);
        DashDiskTotal.Text = $"von {FormatHelper.FormatBytes(snap.TotalDiskBytes)} gesamt";
        double diskUsedPct = snap.TotalDiskBytes > 0
            ? (double)(snap.TotalDiskBytes - snap.FreeDiskBytes) / snap.TotalDiskBytes * 100.0
            : 0;
        DashDiskBar.Value = diskUsedPct;

        DashLoadStatus.Text = snap.LoadLevel;
        DashLoadStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(snap.LoadColor));
        DashProcessSub.Text = $"{snap.ProcessCount} laufende Prozesse";

        DashProcCount.Text = snap.ProcessCount.ToString();
        DashAutostartCount.Text = activeAutostart.ToString();
        DashUnusedCount.Text = unusedCount.ToString();

        ChartCpuNow.Text = $"{snap.CpuPercent:F1} %";
        ChartRamNow.Text = $"{snap.RamPercent:F1} %";

        DashDrivesList.ItemsSource = snap.Drives;

        // System Overview live metrics
        SysCpuLive.Text = $"{snap.CpuPercent:F1} %";
        SysCpuBar.Value = snap.CpuPercent;
        SysRamLive.Text = $"{snap.RamPercent:F1} %";
        SysRamBar.Value = snap.RamPercent;
        SysDrivesList.ItemsSource = snap.Drives;

        if (ViewSystem.Visibility == Visibility.Visible)
            SysUptime.Text = SystemMonitorService.GetUptimeString();

        RenderCharts();
    }

    private void RenderCharts()
    {
        DrawSparkline(CpuChartCanvas, CpuChartLine, CpuChartFill, _monitor.CpuHistory);
        DrawSparkline(RamChartCanvas, RamChartLine, RamChartFill, _monitor.RamHistory);
    }

    private static void DrawSparkline(
        Canvas canvas, System.Windows.Shapes.Polyline line, System.Windows.Shapes.Polygon fill, Queue<double> values)
    {
        double w = canvas.ActualWidth;
        double h = canvas.ActualHeight;
        if (w <= 4 || h <= 4 || values.Count < 2) return;

        var pts = new PointCollection();
        var fillPts = new PointCollection { new Point(0, h) };

        int i = 0;
        int last = values.Count - 1;
        foreach (var v in values)
        {
            double x = (double)i / last * w;
            double y = h - (Math.Clamp(v, 0, 100) / 100.0 * (h - 14)) - 4;
            var pt = new Point(x, y);
            pts.Add(pt);
            fillPts.Add(pt);
            i++;
        }

        fillPts.Add(new Point(w, h));
        line.Points = pts;
        fill.Points = fillPts;
    }

    private void ChartCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RenderCharts();

    private void LoadStaticSystemInfo()
    {
        var info = SystemMonitorService.GetStaticSystemInfo();
        SysCpuModel.Text = info.CpuModel;
        SysCpuCores.Text = string.IsNullOrWhiteSpace(info.CpuSpeed)
            ? $"{info.LogicalCores} logische Kerne"
            : $"{info.LogicalCores} logische Kerne · {info.CpuSpeed}";
        SysRamCapacity.Text = FormatHelper.FormatBytes(info.TotalRamBytes);
        SysGpu.Text = info.GpuModel;
        SysWinVersion.Text = info.WindowsVersion;
        SysWinBuild.Text = $"Build {info.WindowsBuild} · {info.Architecture}";
        SysHostUser.Text = $"{info.MachineName} · {info.UserName}";
        SysUptime.Text = info.Uptime;
    }

    private async void GlobalRefresh_Click(object sender, RoutedEventArgs e)
    {
        await RefreshAllDataAsync();
        ShowToast("Systemdaten wurden aktualisiert.");
    }

    private async Task RefreshAllDataAsync()
    {
        if (_isBusyRefreshingProcesses) return;
        _isBusyRefreshingProcesses = true;
        try
        {
            await Task.Run(() =>
            {
                _startupEntries = _startupService.GetStartupEntries();
                _allProcesses = _processService.GetProcesses(_startupEntries);
                _installedPrograms = _installedService.GetInstalledPrograms();
            });
            ApplyStartupFilter();
            ApplyProcessFilter();
            ApplyUnusedFilter();
            UpdateLiveMetrics();
            UpdateRecycleBinBadge();
        }
        finally
        {
            _isBusyRefreshingProcesses = false;
        }
    }

    // ==================== PROCESSES ====================

    private void ProcFilter_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string tag)
        {
            _procFilter = tag;
            ApplyProcessFilter();
        }
    }

    private void ProcSearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyProcessFilter();

    private void ApplyProcessFilter()
    {
        if (ProcessesGrid == null) return;

        ProcCountA.Text = _allProcesses.Count(p => p.Category == ProcessCategory.CategoryA_AutostartBackground).ToString();
        ProcCountB.Text = _allProcesses.Count(p => p.Category == ProcessCategory.CategoryB_SafeToStop).ToString();
        ProcCountC.Text = _allProcesses.Count(p => p.Category == ProcessCategory.CategoryC_ProtectedWindows).ToString();
        ProcCountD.Text = _allProcesses.Count(p => p.Category == ProcessCategory.CategoryD_Unknown).ToString();

        string q = ProcSearchBox.Text.Trim();
        IEnumerable<ManagedProcessItem> filtered = _allProcesses;

        filtered = _procFilter switch
        {
            "A" => filtered.Where(p => p.Category == ProcessCategory.CategoryA_AutostartBackground),
            "B" => filtered.Where(p => p.Category == ProcessCategory.CategoryB_SafeToStop),
            "C" => filtered.Where(p => p.Category == ProcessCategory.CategoryC_ProtectedWindows),
            "D" => filtered.Where(p => p.Category == ProcessCategory.CategoryD_Unknown),
            _ => filtered
        };

        if (!string.IsNullOrWhiteSpace(q))
        {
            filtered = filtered.Where(p =>
                p.ProgramName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || p.ProcessName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || p.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        ProcessesGrid.ItemsSource = filtered.ToList();
    }

    private async void StopSingleProcess_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.DataContext is not ManagedProcessItem item) return;

        if (!item.CanStop)
        {
            ShowToast($"\"{item.ProgramName}\" ist geschützt und kann nicht beendet werden.", true);
            return;
        }

        var confirm = MessageBox.Show(
            $"Möchtest du das Programm \"{item.ProgramName}\" ({item.ProcessName}, PID {item.Pid}) wirklich beenden?",
            "Prozess beenden",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes) return;

        var (ok, msg) = _processService.TerminateProcess(item);
        ShowToast(msg, !ok);
        await Task.Delay(350);
        await RefreshProcessesOnlyAsync();
    }

    private async void BulkStopCategoryB_Click(object sender, RoutedEventArgs e)
    {
        var selected = _allProcesses
            .Where(p => p.IsSelected && p.Category == ProcessCategory.CategoryB_SafeToStop)
            .ToList();

        if (selected.Count == 0)
        {
            ShowToast("Keine Programme der Kategorie B ausgewählt.", true);
            return;
        }

        var confirm = MessageBox.Show(
            $"Sollen {selected.Count} ausgewählte Programme der Kategorie B gleichzeitig beendet werden?",
            "Mehrere Programme stoppen",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        int okCount = 0;
        foreach (var p in selected)
        {
            var (ok, _) = _processService.TerminateProcess(p);
            if (ok) okCount++;
        }

        ShowToast($"{okCount} von {selected.Count} Programmen beendet.");
        await Task.Delay(350);
        await RefreshProcessesOnlyAsync();
    }

    private async void DisableProcAutostart_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.DataContext is not ManagedProcessItem item) return;

        var match = _startupEntries.FirstOrDefault(s =>
            s.DisplayName.Equals(item.AutostartEntryName, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(s.FilePath) && s.FilePath.Equals(item.FilePath, StringComparison.OrdinalIgnoreCase)));

        if (match == null)
        {
            ShowToast("Kein passender Autostart-Eintrag gefunden.", true);
            return;
        }

        var (ok, msg) = _startupService.SetStartupEnabled(match, false);
        ShowToast(msg, !ok);
        await RefreshProcessesOnlyAsync();
    }

    private async Task RefreshProcessesOnlyAsync()
    {
        await Task.Run(() =>
        {
            _startupEntries = _startupService.GetStartupEntries();
            _allProcesses = _processService.GetProcesses(_startupEntries);
        });
        ApplyStartupFilter();
        ApplyProcessFilter();
    }

    // ==================== AUTOSTART ====================

    private void AutoFilter_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string tag)
        {
            _autoFilter = tag;
            ApplyStartupFilter();
        }
    }

    private void AutoSearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyStartupFilter();

    private void ApplyStartupFilter()
    {
        if (AutostartGrid == null) return;

        AutoTotalCount.Text = _startupEntries.Count.ToString();
        AutoActiveCount.Text = _startupEntries.Count(s => s.IsEnabled).ToString();
        AutoUnknownCount.Text = _startupEntries.Count(s => s.IsUnknown).ToString();

        string q = AutoSearchBox.Text.Trim();
        IEnumerable<StartupEntryItem> filtered = _startupEntries;

        filtered = _autoFilter switch
        {
            "Active" => filtered.Where(s => s.IsEnabled),
            "Disabled" => filtered.Where(s => !s.IsEnabled),
            "Unknown" => filtered.Where(s => s.IsUnknown),
            _ => filtered
        };

        if (!string.IsNullOrWhiteSpace(q))
        {
            filtered = filtered.Where(s =>
                s.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.StartType.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        AutostartGrid.ItemsSource = filtered.ToList();
    }

    private void ToggleAutostart_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.DataContext is not StartupEntryItem entry) return;

        var (ok, msg) = _startupService.SetStartupEnabled(entry, !entry.IsEnabled);
        ShowToast(msg, !ok);
        ApplyStartupFilter();
        UpdateLiveMetrics();
    }

    // ==================== UNUSED PROGRAMS ====================

    private void UnusedFilter_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string tag)
        {
            _unusedFilter = tag;
            ApplyUnusedFilter();
        }
    }

    private void UnusedSearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyUnusedFilter();

    private void ApplyUnusedFilter()
    {
        if (UnusedGrid == null) return;

        UnusedTotalCount.Text = _installedPrograms.Count.ToString();
        var oldItems = _installedPrograms.Where(p => p.IsLongUnused).ToList();
        UnusedOldCount.Text = oldItems.Count.ToString();
        UnusedSpaceText.Text = FormatHelper.FormatBytes(oldItems.Sum(p => p.SizeBytes));

        string q = UnusedSearchBox.Text.Trim();
        IEnumerable<InstalledProgramItem> filtered = _installedPrograms;

        if (_unusedFilter == "Old")
            filtered = filtered.Where(p => p.IsLongUnused);

        if (!string.IsNullOrWhiteSpace(q))
        {
            filtered = filtered.Where(p =>
                p.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || p.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        UnusedGrid.ItemsSource = filtered.ToList();
    }

    private void UninstallSingle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.DataContext is not InstalledProgramItem item) return;

        var confirm = MessageBox.Show(
            $"Möchtest du die Deinstallation für \"{item.Name}\" starten?",
            "Programm deinstallieren",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        var (ok, msg) = _installedService.LaunchUninstaller(item);
        ShowToast(msg, !ok);
    }

    private void UninstallSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = _installedPrograms.Where(p => p.IsSelected).ToList();
        if (selected.Count == 0)
        {
            ShowToast("Bitte zuerst mindestens ein Programm auswählen.", true);
            return;
        }

        var confirm = MessageBox.Show(
            $"Sollen die Deinstallationsassistenten für {selected.Count} ausgewählte Programme gestartet werden?",
            "Mehrere Programme deinstallieren",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        int launched = 0;
        foreach (var item in selected)
        {
            var (ok, _) = _installedService.LaunchUninstaller(item);
            if (ok) launched++;
        }
        ShowToast($"{launched} Deinstallationsvorgänge gestartet.");
    }

    // ==================== STORAGE MANAGER ====================

    private void StorageTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || sender is not RadioButton rb || rb.Tag is not string tag) return;

        _storageMode = tag;
        bool isFolders = tag == "Folders";
        StorageFilesCard.Visibility = isFolders ? Visibility.Collapsed : Visibility.Visible;
        StorageFoldersCard.Visibility = isFolders ? Visibility.Visible : Visibility.Collapsed;
        StorageDeleteBtn.IsEnabled = !isFolders;
    }

    private void ChooseStorageFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Ordner oder Laufwerk für Speicheranalyse auswählen",
            InitialDirectory = Directory.Exists(StorageRootBox.Text)
                ? StorageRootBox.Text
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };

        if (dlg.ShowDialog() == true)
            StorageRootBox.Text = dlg.FolderName;
    }

    private async void StartStorageScan_Click(object sender, RoutedEventArgs e)
    {
        string root = StorageRootBox.Text.Trim();
        if (_storageMode != "Temp" && !Directory.Exists(root))
        {
            ShowToast("Der ausgewählte Ordner existiert nicht.", true);
            return;
        }

        _storageCts?.Cancel();
        _storageCts = new CancellationTokenSource();
        var ct = _storageCts.Token;

        StorageScanBtn.IsEnabled = false;
        StorageCancelBtn.IsEnabled = true;
        StorageStatusText.Text = "Scan läuft...";

        var progress = new Progress<string>(msg => StorageStatusText.Text = msg);

        try
        {
            if (_storageMode == "Large")
            {
                _storageFiles = await _storageService.ScanLargeFilesAsync(root, 100L * 1024 * 1024, progress, ct);
                StorageFilesGrid.ItemsSource = _storageFiles;
                StorageStatusText.Text = $"{_storageFiles.Count} große Dateien gefunden (≥ 100 MB, gesamt {FormatHelper.FormatBytes(_storageFiles.Sum(f => f.SizeBytes))}).";
            }
            else if (_storageMode == "Dupes")
            {
                _storageFiles = await _storageService.ScanDuplicateFilesAsync(root, 1L * 1024 * 1024, progress, ct);
                StorageFilesGrid.ItemsSource = _storageFiles;
                long dupBytes = _storageFiles.Where(f => !f.IsDuplicateOriginal).Sum(f => f.SizeBytes);
                StorageStatusText.Text = $"{_storageFiles.Count} Dateien in Duplikat-Gruppen ({FormatHelper.FormatBytes(dupBytes)} einsparbar).";
            }
            else if (_storageMode == "Temp")
            {
                _storageFiles = await _storageService.ScanTempFilesAsync(progress, ct);
                StorageFilesGrid.ItemsSource = _storageFiles;
                StorageStatusText.Text = $"{_storageFiles.Count} temporäre Dateien gefunden (gesamt {FormatHelper.FormatBytes(_storageFiles.Sum(f => f.SizeBytes))}).";
            }
            else if (_storageMode == "Folders")
            {
                _storageFolders = await _storageService.AnalyzeFoldersAsync(root, progress, ct);
                StorageFoldersGrid.ItemsSource = _storageFolders;
                StorageStatusText.Text = $"{_storageFolders.Count} Unterordner analysiert (gesamt {FormatHelper.FormatBytes(_storageFolders.Sum(f => f.SizeBytes))}).";
            }
        }
        catch (OperationCanceledException)
        {
            StorageStatusText.Text = "Scan wurde abgebrochen.";
        }
        catch (Exception ex)
        {
            StorageStatusText.Text = $"Fehler beim Scan: {ex.Message}";
        }
        finally
        {
            StorageScanBtn.IsEnabled = true;
            StorageCancelBtn.IsEnabled = false;
            UpdateRecycleBinBadge();
        }
    }

    private void CancelStorageScan_Click(object sender, RoutedEventArgs e) => _storageCts?.Cancel();

    private void RevealSelectedStorage_Click(object sender, RoutedEventArgs e)
    {
        if (_storageMode == "Folders" && StorageFoldersGrid.SelectedItem is StorageFolderItem folder)
        {
            StorageManagerService.RevealInExplorer(folder.FullPath);
        }
        else if (StorageFilesGrid.SelectedItem is StorageFileItem file)
        {
            StorageManagerService.RevealInExplorer(file.FullPath);
        }
    }

    private void DeleteSelectedStorage_Click(object sender, RoutedEventArgs e)
    {
        var selected = _storageFiles.Where(f => f.IsSelected).ToList();
        if (selected.Count == 0)
        {
            ShowToast("Keine Dateien zum Löschen ausgewählt.", true);
            return;
        }

        long totalBytes = selected.Sum(f => f.SizeBytes);
        var confirm = MessageBox.Show(
            $"Sollen {selected.Count} ausgewählte Dateien ({FormatHelper.FormatBytes(totalBytes)}) sicher in den Papierkorb verschoben werden?\n\nBitte überprüfe deine Auswahl sorgfältig, insbesondere bei wichtigen oder großen Dateien.",
            "Dateien sicher löschen",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes) return;

        var (deleted, failed, freed) = StorageManagerService.DeleteFiles(selected, useRecycleBin: true);
        _storageFiles = _storageFiles.Where(f => File.Exists(f.FullPath)).ToList();
        StorageFilesGrid.ItemsSource = _storageFiles;
        UpdateRecycleBinBadge();

        ShowToast(failed > 0
            ? $"{deleted} gelöscht ({FormatHelper.FormatBytes(freed)}), {failed} fehlgeschlagen."
            : $"{deleted} Dateien in den Papierkorb verschoben ({FormatHelper.FormatBytes(freed)}).",
            failed > 0);
    }

    private void UpdateRecycleBinBadge()
    {
        var (size, count) = StorageManagerService.GetRecycleBinInfo();
        RecycleBinBadge.Text = count > 0
            ? $"Papierkorb: {count} Elemente ({FormatHelper.FormatBytes(size)})"
            : "Papierkorb: leer";
    }
}
