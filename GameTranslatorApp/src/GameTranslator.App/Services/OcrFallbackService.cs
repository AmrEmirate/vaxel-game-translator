using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Web;
using GameTranslator.Core.Services;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace GameTranslator.App.Services;

/// <summary>
/// Safe Screen OCR Mode untuk game ber-Anti-Cheat (has_anticheat: true).
/// Menggunakan Win32 GDI BitBlt + WinRT Windows.Media.Ocr tanpa menyentuh memori game.
/// Jika teks belum ada di SQLite lokal, opsional menerjemahkan via Google Translate endpoint.
/// </summary>
public sealed class OcrFallbackService : IDisposable
{
    private readonly TranslationDatabaseService _db;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private readonly OcrEngine? _ocrEngine;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private string _lastOcrText = string.Empty;

    public event Action<TranslationLookupResult>? OcrSubtitleTranslated;
    public event Action<string>? StatusChanged;

    public bool IsRunning { get; private set; }
    public bool UseOnlineFallback { get; set; } = true;

    // Region layar default: area subtitle bawah-tengah (rasio 0..1 dari resolusi layar)
    public double RegionLeftRatio { get; set; } = 0.15;
    public double RegionTopRatio { get; set; } = 0.72;
    public double RegionWidthRatio { get; set; } = 0.70;
    public double RegionHeightRatio { get; set; } = 0.22;

    public OcrFallbackService(TranslationDatabaseService db)
    {
        _db = db;
        try
        {
            _ocrEngine = OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US"))
                         ?? OcrEngine.TryCreateFromUserProfileLanguages();
        }
        catch
        {
            _ocrEngine = null;
        }
    }

    public void Start(int pollIntervalMs = 650)
    {
        if (IsRunning) return;
        if (_ocrEngine is null)
        {
            StatusChanged?.Invoke("Windows.Media.Ocr English language pack not available.");
            return;
        }

        _cts = new CancellationTokenSource();
        IsRunning = true;
        StatusChanged?.Invoke("Safe OCR Mode active (Windows.Media.Ocr, zero memory access)");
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

    public async Task<TranslationLookupResult> ProcessCapturedTextAsync(string capturedText, CancellationToken ct = default)
    {
        var result = _db.Translate(capturedText);
        if (!result.Found && UseOnlineFallback && !string.IsNullOrWhiteSpace(capturedText))
        {
            var online = await TryTranslateOnlineAsync(capturedText, ct);
            if (!string.IsNullOrWhiteSpace(online))
            {
                _db.UpsertTranslation(capturedText, online, "ocr-cache");
                result = new TranslationLookupResult(capturedText, online, true, result.LatencyMs);
            }
        }

        OcrSubtitleTranslated?.Invoke(result);
        return result;
    }

    private async Task CaptureLoopAsync(int pollIntervalMs, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var text = await CaptureAndRecognizeAsync(ct);
                if (!string.IsNullOrWhiteSpace(text) && !string.Equals(text, _lastOcrText, StringComparison.Ordinal))
                {
                    _lastOcrText = text;
                    await ProcessCapturedTextAsync(text, ct);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Keep polling safely
            }

            await Task.Delay(pollIntervalMs, ct);
        }
    }

    private async Task<string?> CaptureAndRecognizeAsync(CancellationToken ct)
    {
        if (_ocrEngine is null) return null;

        int screenW = GetSystemMetrics(0); // SM_CXSCREEN
        int screenH = GetSystemMetrics(1); // SM_CYSCREEN
        if (screenW <= 0 || screenH <= 0) return null;

        int x = Math.Max(0, (int)(screenW * RegionLeftRatio));
        int y = Math.Max(0, (int)(screenH * RegionTopRatio));
        int w = Math.Max(100, Math.Min(screenW - x, (int)(screenW * RegionWidthRatio)));
        int h = Math.Max(40, Math.Min(screenH - y, (int)(screenH * RegionHeightRatio)));

        byte[] bmpBytes = CaptureScreenRegionAsBmp(x, y, w, h);
        using var ras = new InMemoryRandomAccessStream();
        await ras.WriteAsync(bmpBytes.AsBufferCompat());
        ras.Seek(0);

        var decoder = await BitmapDecoder.CreateAsync(ras);
        using var softwareBitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        var ocrResult = await _ocrEngine.RecognizeAsync(softwareBitmap);
        ct.ThrowIfCancellationRequested();

        var recognized = ocrResult?.Text?.Trim();
        return string.IsNullOrWhiteSpace(recognized) ? null : recognized;
    }

    private async Task<string?> TryTranslateOnlineAsync(string text, CancellationToken ct)
    {
        try
        {
            var encoded = Uri.EscapeDataString(text);
            var url = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl=en&tl=id&dt=t&q={encoded}";
            var json = await _http.GetStringAsync(url, ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0) return null;

            var sb = new System.Text.StringBuilder();
            foreach (var seg in root[0].EnumerateArray())
            {
                if (seg.ValueKind == JsonValueKind.Array && seg.GetArrayLength() > 0)
                {
                    sb.Append(seg[0].GetString());
                }
            }
            return sb.ToString().Trim();
        }
        catch
        {
            return null;
        }
    }

    private static byte[] CaptureScreenRegionAsBmp(int x, int y, int width, int height)
    {
        IntPtr hdcScreen = GetDC(IntPtr.Zero);
        IntPtr hdcMem = CreateCompatibleDC(hdcScreen);
        IntPtr hBitmap = CreateCompatibleBitmap(hdcScreen, width, height);
        IntPtr hOld = SelectObject(hdcMem, hBitmap);

        try
        {
            BitBlt(hdcMem, 0, 0, width, height, hdcScreen, x, y, 0x00CC0020); // SRCCOPY

            var bmi = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height, // top-down
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0 // BI_RGB
            };

            int imageSize = width * height * 4;
            byte[] pixels = new byte[imageSize];
            GetDIBits(hdcMem, hBitmap, 0, (uint)height, pixels, ref bmi, 0);

            using var ms = new MemoryStream(54 + imageSize);
            using var bw = new BinaryWriter(ms);
            // BITMAPFILEHEADER (14 bytes)
            bw.Write((ushort)0x4D42); // "BM"
            bw.Write(54 + imageSize);
            bw.Write((ushort)0);
            bw.Write((ushort)0);
            bw.Write(54);
            // BITMAPINFOHEADER (40 bytes)
            bw.Write(bmi.biSize);
            bw.Write(bmi.biWidth);
            bw.Write(bmi.biHeight);
            bw.Write(bmi.biPlanes);
            bw.Write(bmi.biBitCount);
            bw.Write(bmi.biCompression);
            bw.Write(imageSize);
            bw.Write(0);
            bw.Write(0);
            bw.Write(0);
            bw.Write(0);
            bw.Write(pixels);
            return ms.ToArray();
        }
        finally
        {
            SelectObject(hdcMem, hOld);
            DeleteObject(hBitmap);
            DeleteDC(hdcMem);
            ReleaseDC(IntPtr.Zero, hdcScreen);
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _http.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSrc, int xSrc, int ySrc, int rop);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint cLines, [Out] byte[] lpvBits, ref BITMAPINFOHEADER lpbmi, uint usage);
}

internal static class BufferCompatExtensions
{
    public static Windows.Storage.Streams.IBuffer AsBufferCompat(this byte[] bytes)
        => System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(bytes);
}
