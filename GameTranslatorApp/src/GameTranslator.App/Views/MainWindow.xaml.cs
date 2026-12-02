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
        ? "OCR LOCKED (ANTI-CHEAT)"
        : $"DIRECT HOOK • {Profile.HookAdapter}";

    public Brush ModeBadgeBg => new SolidColorBrush(
        (Color)ColorConverter.ConvertFromString(Profile.HasAnticheat ? "#451A03" : "#064E3B"));

    public Brush ModeBadgeFg => new SolidColorBrush(
        (Color)ColorConverter.ConvertFromString(Profile.HasAnticheat ? "#F59E0B" : "#10B981"));

    public string ActionButtonText => IsInstalled ? "Activate Pack" : "Download Pack";
    public string PackStatusText => IsInstalled ? "Installed (Ready)" : "Not Downloaded";
}

public partial class MainWindow : Window
{
    private readonly PackManagerService _packManager = new();
    private readonly TranslationDatabaseService _db = new();
    private readonly NamedPipeServerService _pipeServer;
    private readonly OcrFallbackService _ocrFallback;
    private readonly ProcessWatcherService _processWatcher = new();
    private readonly OverlayWindow _overlay = new();

    private GameProfile? _activeProfile;
    private bool _overlayVisible;

    public MainWindow()
    {
        InitializeComponent();

        _pipeServer = new NamedPipeServerService(_db);
        _ocrFallback = new OcrFallbackService(_db);
        _pipeServer.SubtitleTranslated += OnPipeSubtitleTranslated;
        _ocrFallback.OcrSubtitleTranslated += res => Dispatcher.Invoke(() =>
        {
            _overlay.UpdateSubtitle(res.TranslatedText, res.LatencyMs, res.Found);
            AppendLog($"[OCR {res.LatencyMs:F3}ms] \"{res.OriginalText}\" -> \"{res.TranslatedText}\"");
        });
        _pipeServer.StatusChanged += msg => Dispatcher.Invoke(() =>
        {
            PipeStatusText.Text = msg;
            AppendLog($"[PIPE] {msg}");
        });

        _processWatcher.GameDetected += profile => Dispatcher.Invoke(() =>
        {
            AppendLog($"[WATCHER] Detected running game: {profile.Title} ({profile.ProcessName})");
            ActivateGameProfile(profile);
        });

        _processWatcher.GameExited += gameId => Dispatcher.Invoke(() =>
        {
            AppendLog($"[WATCHER] Game exited: {gameId}");
        });

        Loaded += async (_, _) => await InitializeAsync();
        Closing += async (_, _) =>
        {
            _processWatcher.Stop();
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

        var cards = merged.Values
            .Select(p => new GameCardViewModel
            {
                Profile = p,
                IsInstalled = _packManager.IsPackInstalled(p.GameId)
            })
            .ToList();

        GamesItemsControl.ItemsSource = cards;
        _processWatcher.SetProfiles(installed);
        AppendLog($"[CATALOG] Loaded {cards.Count} game profiles ({installed.Count} installed locally).");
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
            ? "Mode: OCR Safe (Hook Locked)"
            : $"Mode: {mode}";
        SidebarDbStats.Text = $"Cached Rows: {_db.CachedEntryCount:N0}";

        if (profile.HasAnticheat)
        {
            _ocrFallback.Start();
            AppendLog($"[SECURITY] Anti-Cheat detected on {profile.Title}. Direct Hook DISABLED; locked to Screen OCR.");
        }
        else
        {
            _ = _ocrFallback.StopAsync();
            AppendLog($"[ACTIVE] {profile.Title} ready ({_db.CachedEntryCount:N0} translations in RAM cache).");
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
                AppendLog("[SECURITY] Ignored pipe message because active game has Anti-Cheat.");
                return;
            }

            _overlay.UpdateSubtitle(result.TranslatedText, result.LatencyMs, result.Found);
            AppendLog($"[SUBTITLE {result.LatencyMs:F3}ms] \"{result.OriginalText}\" -> \"{result.TranslatedText}\"");
        });
    }

    private async void GameAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: GameCardViewModel vm }) return;

        if (vm.IsInstalled)
        {
            ActivateGameProfile(vm.Profile);
            return;
        }

        try
        {
            AppendLog($"[DOWNLOAD] Downloading pack for {vm.Title}...");
            await _packManager.DownloadAndInstallPackAsync(vm.Profile);
            await LoadGamesAsync();
            ActivateGameProfile(vm.Profile);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Gagal mengunduh pack: {ex.Message}", "Download Error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void TestTranslate_Click(object sender, RoutedEventArgs e)
    {
        var input = TestInputBox.Text;
        if (string.IsNullOrWhiteSpace(input)) return;

        var result = _db.Translate(input);
        TestResultText.Text = result.Found
            ? $"[{result.LatencyMs:F3} ms] {result.TranslatedText}"
            : $"[{result.LatencyMs:F3} ms] (Not in DB, passthrough) {result.TranslatedText}";

        if (!_overlayVisible) ShowOverlay();
        _overlay.UpdateSubtitle(result.TranslatedText, result.LatencyMs, result.Found);
        AppendLog($"[TEST {result.LatencyMs:F3}ms] \"{result.OriginalText}\" -> \"{result.TranslatedText}\"");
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
            MessageBox.Show($"Mod berhasil dipasang ke:\n{dest}", "One-Click Mod Installer", MessageBoxButton.OK, MessageBoxImage.Information);
            AppendLog($"[MOD] Installed .pak to {dest}");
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
            ToggleOverlayBtn.Content = "Show Click-Through Overlay";
        }
        else
        {
            ShowOverlay();
        }
    }

    private void ShowOverlay()
    {
        _overlay.Show();
        _overlayVisible = true;
        ToggleOverlayBtn.Content = "Hide Overlay";
    }

    private void OverlayStyle_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _overlay?.ApplyStyle(FontSizeSlider.Value, 0.92);
    }

    private async void RefreshCatalog_Click(object sender, RoutedEventArgs e) => await LoadGamesAsync();

    private void NavCatalog_Click(object sender, RoutedEventArgs e)
    {
        CatalogPanel.Visibility = Visibility.Visible;
        MonitorPanel.Visibility = Visibility.Collapsed;
        SettingsPanel.Visibility = Visibility.Collapsed;
    }

    private void NavMonitor_Click(object sender, RoutedEventArgs e)
    {
        CatalogPanel.Visibility = Visibility.Collapsed;
        MonitorPanel.Visibility = Visibility.Visible;
        SettingsPanel.Visibility = Visibility.Collapsed;
    }

    private void NavSettings_Click(object sender, RoutedEventArgs e)
    {
        CatalogPanel.Visibility = Visibility.Collapsed;
        MonitorPanel.Visibility = Visibility.Collapsed;
        SettingsPanel.Visibility = Visibility.Visible;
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
