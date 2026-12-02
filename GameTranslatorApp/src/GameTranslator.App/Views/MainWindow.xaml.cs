using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GameTranslator.App.Services;
using GameTranslator.Core.Models;
using GameTranslator.Core.Services;
using Microsoft.Win32;

namespace GameTranslator.App.Views;

public sealed class GameCardViewModel
{
    public required GameProfile Profile { get; init; }
    public required bool IsInstalled { get; init; }
    public string Title => Profile.Title;
    public string Engine => Profile.Engine.ToUpperInvariant();
    public string ProcessName => Profile.ProcessName;
    public string Description => Profile.Description ?? $"Pack v{Profile.Version}";

    public string ModeBadgeText => Profile.HasAnticheat
        ? "OCR AMAN (ANTI-CHEAT)"
        : $"DIRECT HOOK • {Profile.HookAdapter}";

    public Brush ModeBadgeBg => new SolidColorBrush(
        (Color)ColorConverter.ConvertFromString(Profile.HasAnticheat ? "#451A03" : "#064E3B"));

    public Brush ModeBadgeFg => new SolidColorBrush(
        (Color)ColorConverter.ConvertFromString(Profile.HasAnticheat ? "#F59E0B" : "#10B981"));

    public string ActionButtonText => IsInstalled ? "Aktifkan Pack" : "Unduh Pack";
    public string PackStatusText => IsInstalled ? "Terpasang (Siap)" : "Belum Diunduh";
    public Brush StatusColor => new SolidColorBrush(
        (Color)ColorConverter.ConvertFromString(IsInstalled ? "#10B981" : "#94A3B8"));
}

public partial class MainWindow : Window
{
    private readonly PackManagerService _packManager = new();
    private readonly TranslationDatabaseService _db = new();
    private readonly NamedPipeServerService _pipeServer;
    private readonly OcrFallbackService _ocrFallback;
    private readonly ProcessWatcherService _processWatcher = new();
    private readonly OverlayWindow _overlay = new();

    private List<GameCardViewModel> _allCards = new();
    private GameProfile? _activeProfile;
    private bool _overlayVisible;
    private bool _isDragMode;

    public MainWindow()
    {
        InitializeComponent();

        _pipeServer = new NamedPipeServerService(_db);
        _ocrFallback = new OcrFallbackService(_db);
        _pipeServer.SubtitleTranslated += OnPipeSubtitleTranslated;
        _pipeServer.StatusChanged += msg => Dispatcher.Invoke(() =>
        {
            PipeStatusText.Text = msg;
            AppendLog($"[PIPE] {msg}");
        });

        _ocrFallback.OcrSubtitleTranslated += res => Dispatcher.Invoke(() =>
        {
            _overlay.UpdateSubtitle(res.TranslatedText, res.LatencyMs, res.Found);
            AppendLog($"[OCR {res.LatencyMs:F3}ms] \"{res.OriginalText}\" -> \"{res.TranslatedText}\"");
        });
        _ocrFallback.StatusChanged += msg => Dispatcher.Invoke(() => AppendLog($"[OCR] {msg}"));

        _processWatcher.GameDetected += profile => Dispatcher.Invoke(() =>
        {
            AppendLog($"[WATCHER] Game terdeteksi: {profile.Title} ({profile.ProcessName})");
            ActivateGameProfile(profile);
        });

        _processWatcher.GameExited += gameId => Dispatcher.Invoke(() =>
        {
            AppendLog($"[WATCHER] Game ditutup: {gameId}");
        });

        Loaded += async (_, _) => await InitializeAsync();
        Closing += async (_, _) =>
        {
            _processWatcher.Stop();
            await _ocrFallback.StopAsync();
            await _pipeServer.StopAsync();
            _overlay.Close();
            _db.Dispose();
        };
    }

    private async Task InitializeAsync()
    {
        _pipeServer.Start();
        await LoadGamesAsync();
        _processWatcher.Start();
    }

    private async Task LoadGamesAsync()
    {
        var catalog = await _packManager.LoadCatalogAsync();
        var installed = _packManager.GetInstalledPacks();

        var merged = new Dictionary<string, GameProfile>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in catalog.Games) merged[g.GameId] = g;
        foreach (var g in installed) merged[g.GameId] = g;

        _allCards = merged.Values
            .Select(p => new GameCardViewModel
            {
                Profile = p,
                IsInstalled = _packManager.IsPackInstalled(p.GameId)
            })
            .ToList();

        ApplyGameFilter();
        _processWatcher.SetProfiles(installed);
        AppendLog($"[CATALOG] {_allCards.Count} game dimuat ({installed.Count} pack terpasang).");
    }

    private void ApplyGameFilter()
    {
        var q = SearchGameBox?.Text?.Trim() ?? string.Empty;
        GamesItemsControl.ItemsSource = string.IsNullOrEmpty(q)
            ? _allCards
            : _allCards.Where(c =>
                c.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                c.ProcessName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                c.Engine.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void ActivateGameProfile(GameProfile profile)
    {
        _activeProfile = profile;
        var mode = profile.ResolveEffectiveMode();
        var dbPath = _packManager.GetPackDatabasePath(profile.GameId);

        if (File.Exists(dbPath))
        {
            _db.Open(dbPath, preloadIntoMemory: true);
        }

        SidebarActiveGame.Text = profile.Title;
        SidebarActiveMode.Text = profile.HasAnticheat
            ? "Mode: OCR Aman (Hook Dikunci)"
            : $"Mode: {mode}";
        SidebarDbStats.Text = $"{_db.CachedEntryCount:N0} baris terjemahan";

        if (profile.HasAnticheat)
        {
            _ocrFallback.UseOnlineFallback = ChkOnlineFallback.IsChecked == true;
            _ocrFallback.Start();
            BtnToggleOcr.Content = "Hentikan Screen OCR";
            AppendLog($"[SECURITY] Anti-Cheat terdeteksi pada {profile.Title}. Direct Hook dinonaktifkan; Screen OCR aktif.");
        }
        else
        {
            _ = _ocrFallback.StopAsync();
            BtnToggleOcr.Content = "Mulai Screen OCR";
            AppendLog($"[ACTIVE] {profile.Title} aktif ({_db.CachedEntryCount:N0} baris di RAM cache).");
        }

        if (!_overlayVisible)
        {
            ShowOverlay();
        }
    }

    private void OnPipeSubtitleTranslated(TranslationLookupResult result)
    {
        Dispatcher.Invoke(() =>
        {
            if (_activeProfile?.HasAnticheat == true)
            {
                AppendLog("[SECURITY] Pesan pipe diabaikan karena game aktif memiliki Anti-Cheat.");
                return;
            }

            _overlay.UpdateSubtitle(result.TranslatedText, result.LatencyMs, result.Found);
            AppendLog($"[SUBTITLE {result.LatencyMs:F3}ms] \"{result.OriginalText}\" -> \"{result.TranslatedText}\"");
        });
    }

    private async void GameAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not GameCardViewModel vm) return;

        if (vm.IsInstalled)
        {
            ActivateGameProfile(vm.Profile);
            return;
        }

        btn.IsEnabled = false;
        btn.Content = "Mengunduh...";
        try
        {
            AppendLog($"[DOWNLOAD] Mengunduh pack untuk {vm.Title}...");
            await _packManager.DownloadAndInstallPackAsync(vm.Profile);
            await LoadGamesAsync();
            ActivateGameProfile(vm.Profile);
        }
        catch (Exception ex)
        {
            btn.IsEnabled = true;
            btn.Content = "Unduh Pack";
            MessageBox.Show($"Gagal mengunduh pack: {ex.Message}", "Download Error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void ImportCsvPack_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Pilih File CSV Terjemahan (source_text,target_text)",
            Filter = "CSV Files (*.csv)|*.csv"
        };
        if (dlg.ShowDialog() != true) return;

        var title = string.IsNullOrWhiteSpace(NewGameTitleBox.Text) ? "Custom Game" : NewGameTitleBox.Text.Trim();
        var proc = string.IsNullOrWhiteSpace(NewGameProcessBox.Text) ? "Game.exe" : NewGameProcessBox.Text.Trim();
        var engine = (NewGameEngineBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "unreal4";
        var gameId = string.Concat(title.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '_')).Trim('_');
        if (string.IsNullOrEmpty(gameId)) gameId = "custom_game";

        var profile = new GameProfile
        {
            GameId = gameId,
            Title = title,
            ProcessName = proc,
            Engine = engine,
            HasAnticheat = NewGameAnticheatBox.IsChecked == true,
            RecommendedMode = NewGameAnticheatBox.IsChecked == true ? "ocr_safe" : "direct_hook",
            HookAdapter = engine == "unity" ? "bepinex_tmp_pipe" : "ue4ss_subtitle_pipe",
            Description = "Pack lokal hasil impor CSV pengguna."
        };

        try
        {
            int count = await _packManager.ImportCsvAsPackAsync(dlg.FileName, profile);
            ImportPackForm.Visibility = Visibility.Collapsed;
            await LoadGamesAsync();
            ActivateGameProfile(profile);
            MessageBox.Show($"Berhasil mengimpor {count:N0} baris terjemahan untuk {title}.", "Impor Berhasil", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Gagal mengimpor CSV: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void ToggleOcr_Click(object sender, RoutedEventArgs e)
    {
        if (_ocrFallback.IsRunning)
        {
            await _ocrFallback.StopAsync();
            BtnToggleOcr.Content = "Mulai Screen OCR";
        }
        else
        {
            _ocrFallback.UseOnlineFallback = ChkOnlineFallback.IsChecked == true;
            _ocrFallback.Start();
            BtnToggleOcr.Content = "Hentikan Screen OCR";
            if (!_overlayVisible) ShowOverlay();
        }
    }

    private async void TestTranslate_Click(object sender, RoutedEventArgs e)
    {
        var input = TestInputBox.Text;
        if (string.IsNullOrWhiteSpace(input)) return;

        _ocrFallback.UseOnlineFallback = ChkOnlineFallback.IsChecked == true;
        var result = await _ocrFallback.ProcessCapturedTextAsync(input);
        TestResultText.Text = result.Found
            ? $"[{result.LatencyMs:F3} ms] {result.TranslatedText}"
            : $"[{result.LatencyMs:F3} ms] (Belum ada di DB) {result.TranslatedText}";

        if (!_overlayVisible) ShowOverlay();
        _overlay.UpdateSubtitle(result.TranslatedText, result.LatencyMs, result.Found);
    }

    private void InstallUe4ss_Click(object sender, RoutedEventArgs e)
    {
        var folderDlg = new OpenFolderDialog
        {
            Title = "Pilih Folder Binaries\\Win64 Game Target (yang berisi UE4SS)"
        };
        if (folderDlg.ShowDialog() != true) return;

        try
        {
            var dest = _packManager.InstallUe4ssLuaAdapter(folderDlg.FolderName);
            MessageBox.Show($"Adapter UE4SS berhasil dipasang ke:\n{dest}", "Pemasangan Berhasil", MessageBoxButton.OK, MessageBoxImage.Information);
            AppendLog($"[ADAPTER] UE4SS Lua dipasang ke {dest}");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Gagal memasang adapter: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void InstallPakMod_Click(object sender, RoutedEventArgs e)
    {
        var fileDlg = new OpenFileDialog
        {
            Title = "Pilih File Mod Terjemahan (.pak)",
            Filter = "Unreal Pak Files (*.pak)|*.pak"
        };
        if (fileDlg.ShowDialog() != true) return;

        var folderDlg = new OpenFolderDialog
        {
            Title = "Pilih Folder Content\\Paks Game Target"
        };
        if (folderDlg.ShowDialog() != true) return;

        try
        {
            var dest = PackManagerService.InstallUnrealPakMod(fileDlg.FileName, folderDlg.FolderName);
            MessageBox.Show($"Mod berhasil dipasang ke:\n{dest}", "Mod Terpasang", MessageBoxButton.OK, MessageBoxImage.Information);
            AppendLog($"[MOD] File .pak dipasang ke {dest}");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Gagal memasang mod: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ToggleOverlay_Click(object sender, RoutedEventArgs e)
    {
        if (_overlayVisible)
        {
            _overlay.Hide();
            _overlayVisible = false;
            ToggleOverlayBtn.Content = "Tampilkan Overlay";
        }
        else
        {
            ShowOverlay();
        }
    }

    private void ToggleDragOverlay_Click(object sender, RoutedEventArgs e)
    {
        if (!_overlayVisible) ShowOverlay();
        _isDragMode = !_isDragMode;
        _overlay.SetEditMode(_isDragMode);
        DragOverlayBtn.Content = _isDragMode ? "Kunci Posisi Overlay" : "Atur Posisi Overlay";
    }

    private void ResetOverlayPos_Click(object sender, RoutedEventArgs e)
    {
        _overlay.PositionAtBottomCenter();
    }

    private void ShowOverlay()
    {
        _overlay.Show();
        _overlayVisible = true;
        ToggleOverlayBtn.Content = "Sembunyikan Overlay";
    }

    private void OverlayStyle_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_overlay is null || FontSizeSlider is null || OpacitySlider is null) return;
        _overlay.ApplyStyle(FontSizeSlider.Value, OpacitySlider.Value);
    }

    private void SearchGameBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyGameFilter();
    private async void RefreshCatalog_Click(object sender, RoutedEventArgs e) => await LoadGamesAsync();

    private void ToggleImportForm_Click(object sender, RoutedEventArgs e)
    {
        ImportPackForm.Visibility = ImportPackForm.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void SetActiveNav(Button activeBtn)
    {
        var primary = (Style)FindResource("PrimaryBtn");
        var secondary = (Style)FindResource("SecondaryBtn");
        BtnNavCatalog.Style = activeBtn == BtnNavCatalog ? primary : secondary;
        BtnNavMonitor.Style = activeBtn == BtnNavMonitor ? primary : secondary;
        BtnNavSettings.Style = activeBtn == BtnNavSettings ? primary : secondary;
    }

    private void NavCatalog_Click(object sender, RoutedEventArgs e)
    {
        CatalogPanel.Visibility = Visibility.Visible;
        MonitorPanel.Visibility = Visibility.Collapsed;
        SettingsPanel.Visibility = Visibility.Collapsed;
        SetActiveNav(BtnNavCatalog);
    }

    private void NavMonitor_Click(object sender, RoutedEventArgs e)
    {
        CatalogPanel.Visibility = Visibility.Collapsed;
        MonitorPanel.Visibility = Visibility.Visible;
        SettingsPanel.Visibility = Visibility.Collapsed;
        SetActiveNav(BtnNavMonitor);
    }

    private void NavSettings_Click(object sender, RoutedEventArgs e)
    {
        CatalogPanel.Visibility = Visibility.Collapsed;
        MonitorPanel.Visibility = Visibility.Collapsed;
        SettingsPanel.Visibility = Visibility.Visible;
        SetActiveNav(BtnNavSettings);
    }

    private void AppendLog(string message)
    {
        ActivityLogList.Items.Insert(0, $"[{DateTime.Now:HH:mm:ss}] {message}");
        if (ActivityLogList.Items.Count > 150)
        {
            ActivityLogList.Items.RemoveAt(ActivityLogList.Items.Count - 1);
        }
    }
}
