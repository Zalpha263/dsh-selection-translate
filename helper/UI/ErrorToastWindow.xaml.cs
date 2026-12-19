using System.Windows;
using System.Windows.Interop;
using DshSelectionHelper.Native;

namespace DshSelectionHelper.UI;

/// <summary>A short, non-activating local error hint shown near the release point.</summary>
internal partial class ErrorToastWindow : Window
{
    public ErrorToastWindow(ThemePalette palette)
    {
        InitializeComponent();
        palette.ApplyTo(this);
        CardShadow.Color = palette.ShadowColor;
        CardShadow.Opacity = palette.ShadowOpacity;
        SourceInitialized += OnSourceInitialized;
    }

    public void SetMessage(string message)
    {
        MessageText.Text = message;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var style = NativeMethods.GetWindowLongPtrW(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        style |= NativeMethods.WS_EX_NOACTIVATE
            | NativeMethods.WS_EX_TOOLWINDOW
            | NativeMethods.WS_EX_TRANSPARENT;
        NativeMethods.SetWindowLongPtrW(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(style));
    }
}
