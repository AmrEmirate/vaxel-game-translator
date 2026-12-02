using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace GameTranslator.App.Views;

public partial class OverlayWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

    private readonly DispatcherTimer _autoHideTimer;
    private bool _isEditMode;

    public OverlayWindow()
    {
        InitializeComponent();

        _autoHideTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(6)
        };
        _autoHideTimer.Tick += (_, _) =>
        {
            if (_isEditMode) return;
            _autoHideTimer.Stop();
            SubtitleContainer.Visibility = Visibility.Collapsed;
        };

        MouseLeftButtonDown += (_, e) =>
        {
            if (_isEditMode && e.LeftButton == MouseButtonState.Pressed)
            {
                DragMove();
            }
        };

        PositionAtBottomCenter();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyClickThrough(true);
    }

    public void SetEditMode(bool enabled)
    {
        _isEditMode = enabled;
        ApplyClickThrough(!enabled);
        if (enabled)
        {
            _autoHideTimer.Stop();
            SubtitleText.Text = "Geser kotak ini ke posisi subtitle game Anda, lalu klik 'Kunci Posisi Overlay'.";
            LatencyBadge.Text = "EDIT MODE • DRAG TO MOVE";
            SubtitleContainer.Visibility = Visibility.Visible;
        }
        else
        {
            SubtitleContainer.Visibility = Visibility.Collapsed;
        }
    }

    private void ApplyClickThrough(bool clickThrough)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        if (clickThrough)
        {
            SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW);
        }
        else
        {
            SetWindowLong(hwnd, GWL_EXSTYLE, (exStyle & ~WS_EX_TRANSPARENT) | WS_EX_LAYERED | WS_EX_TOOLWINDOW);
        }
    }

    public void PositionAtBottomCenter()
    {
        var workArea = SystemParameters.WorkArea;
        Left = workArea.Left + (workArea.Width - Width) / 2;
        Top = workArea.Bottom - 180;
    }

    public void UpdateSubtitle(string translatedText, double latencyMs = 0, bool matched = true)
    {
        if (string.IsNullOrWhiteSpace(translatedText))
        {
            if (!_isEditMode) SubtitleContainer.Visibility = Visibility.Collapsed;
            return;
        }

        SubtitleText.Text = translatedText;
        LatencyBadge.Text = matched
            ? $"VAXEL LOCAL DB • {latencyMs:F3} ms"
            : $"PASSTHROUGH • {latencyMs:F3} ms";
        SubtitleContainer.Visibility = Visibility.Visible;

        if (!_isEditMode)
        {
            _autoHideTimer.Stop();
            _autoHideTimer.Start();
        }
    }

    public void ApplyStyle(double fontSize, double opacity)
    {
        SubtitleText.FontSize = fontSize;
        SubtitleContainer.Opacity = Math.Clamp(opacity, 0.2, 1.0);
    }
}
