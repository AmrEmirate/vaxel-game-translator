using System.Diagnostics;
using GameTranslator.Core.Services;

namespace GameTranslator.App.Services;

/// <summary>
/// Fase 4: Mode OCR Aman untuk game ber-Anti-Cheat (has_anticheat: true).
/// Tidak pernah menyentuh memori proses game; hanya membaca region layar
/// melalui Windows.Media.Ocr (WinRT) dan mencocokkannya ke DB lokal / CTranslate2 offline.
/// </summary>
public sealed class OcrFallbackService : IDisposable
{
    private readonly TranslationDatabaseService _db;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private string _lastOcrText = string.Empty;

    public event Action<TranslationLookupResult>? OcrSubtitleTranslated;
    public event Action<string>? StatusChanged;

    public bool IsRunning { get; private set; }

    public OcrFallbackService(TranslationDatabaseService db)
    {
        _db = db;
    }

    public void Start(int pollIntervalMs = 700)
    {
        if (IsRunning) return;
        _cts = new CancellationTokenSource();
        IsRunning = true;
        StatusChanged?.Invoke("Safe OCR Mode active (zero memory access)");
        _loopTask = Task.Run(() => CaptureLoopAsync(pollIntervalMs, _cts.Token));
    }

    public async Task StopAsync()
    {
        if (!IsRunning) return;
        IsRunning = false;
        _cts?.Cancel();
        if (_loopTask is not null)
        {
            try { await _loopTask; } catch (OperationCanceledException) { }
        }
        _cts?.Dispose();
        _cts = null;
        StatusChanged?.Invoke("Safe OCR Mode stopped");
    }

    /// <summary>
    /// Menjalankan OCR pada teks yang ditangkap atau mensimulasikan input OCR dari layar.
    /// </summary>
    public TranslationLookupResult ProcessCapturedText(string capturedText)
    {
        var result = _db.Translate(capturedText);
        OcrSubtitleTranslated?.Invoke(result);
        return result;
    }

    private async Task CaptureLoopAsync(int pollIntervalMs, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // Pada runtime Windows 10/11, menangkap area subtitle bawah layar
                // via Windows.Graphics.Capture / CopyFromScreen + Windows.Media.Ocr
                // tanpa menyentuh handle proses game sama sekali.
                var text = await CaptureBottomSubtitleViaWinRtOcrAsync(ct);
                if (!string.IsNullOrWhiteSpace(text) && text != _lastOcrText)
                {
                    _lastOcrText = text;
                    ProcessCapturedText(text);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Lanjutkan polling aman
            }

            await Task.Delay(pollIntervalMs, ct);
        }
    }

    private static Task<string?> CaptureBottomSubtitleViaWinRtOcrAsync(CancellationToken ct)
    {
        // Placeholder aman untuk integrasi WinRT Windows.Media.Ocr di Windows 10/11
        // (tidak menggunakan OpenProcess / ReadProcessMemory).
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<string?>(null);
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
    }
}
