using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using DshSelectionHelper.Native;

namespace DshSelectionHelper.UI;

/// <summary>
/// A tiny no-activate button. It receives the click itself without activating,
/// so the source window stays foreground and keeps its selection for capture.
/// </summary>
internal partial class TranslateButtonWindow : Window
{
    private IntPtr _hwnd;

    public TranslateButtonWindow()
    {
        InitializeComponent();
        var palette = ThemePalette.Current();
        palette.ApplyTo(this);
        Card.Background = new SolidColorBrush(palette.Accent);
        Label.Foreground = new SolidColorBrush(palette.AccentForeground);
        CardShadow.Color = palette.ShadowColor;
        CardShadow.Opacity = palette.ShadowOpacity;
        SourceInitialized += OnSourceInitialized;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        var style = NativeMethods.GetWindowLongPtrW(_hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        style |= NativeMethods.WS_EX_NOACTIVATE
            | NativeMethods.WS_EX_TOOLWINDOW;
        NativeMethods.SetWindowLongPtrW(_hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(style));
    }

    public event Action? Clicked;

    private void OnCardMouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        e.Handled = true;
        Clicked?.Invoke();
    }

    /// <summary>The opaque card rectangle in physical screen pixels (shadow margin excluded).</summary>
    public ButtonHitRegion? GetHitRegion()
    {
        if (_hwnd == IntPtr.Zero || !IsVisible || !NativeMethods.GetWindowRect(_hwnd, out var rect))
        {
            return null;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        var insetX = (int)Math.Round(8.0 * dpi.DpiScaleX);
        var insetY = (int)Math.Round(8.0 * dpi.DpiScaleY);
        var region = new ButtonHitRegion(
            rect.Left + insetX,
            rect.Top + insetY,
            rect.Right - insetX,
            rect.Bottom - insetY);
        return region.Right > region.Left && region.Bottom > region.Top ? region : null;
    }
}
