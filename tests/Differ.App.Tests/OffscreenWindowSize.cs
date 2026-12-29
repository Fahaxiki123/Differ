using System.Windows;
using System.Windows.Media;

namespace Differ.App.Tests;

internal static class OffscreenWindowSize
{
    public static void Show(Window window)
    {
        var width = window.Width;
        var height = window.Height;
        SetMinimum(window, width, height);
        window.Show();
        AssertSize(window, width, height);
    }

    public static void Resize(Window window, double width, double height)
    {
        SetMinimum(window, width, height);
        window.Width = width;
        window.Height = height;
        AssertSize(window, width, height);
    }

    private static void SetMinimum(Window window, double width, double height)
    {
        // Windows caps even off-screen HWNDs at the desktop's maximum track
        // size. Set the actual window minimum, not just the WPF content size:
        // otherwise the right/bottom pixels and child HWNDs can be clipped.
        Assert.True(double.IsFinite(width) && width > 0 && double.IsFinite(height) && height > 0);
        window.MinWidth = width;
        window.MinHeight = height;
    }

    private static void AssertSize(Window window, double width, double height)
    {
        window.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(window);
        // Fractional scaling rounds a DIP request to integral device pixels.
        Assert.True(Math.Abs(window.ActualWidth - width) * dpi.DpiScaleX < 1
            && Math.Abs(window.ActualHeight - height) * dpi.DpiScaleY < 1,
            $"Requested {width}x{height} DIP, got {window.ActualWidth}x{window.ActualHeight}. " +
            $"DPI {dpi.PixelsPerInchX}x{dpi.PixelsPerInchY}, desktop " +
            $"{SystemParameters.VirtualScreenWidth}x{SystemParameters.VirtualScreenHeight}, maximum track " +
            $"{SystemParameters.MaximumWindowTrackWidth}x{SystemParameters.MaximumWindowTrackHeight}.");
    }
}
