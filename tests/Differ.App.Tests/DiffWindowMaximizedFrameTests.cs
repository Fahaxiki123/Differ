using System.Windows;

namespace Differ.App.Tests;

public sealed class DiffWindowMaximizedFrameTests
{
    [Fact]
    public void NormalOrMinimizedWindowUsesZeroFrameInset()
    {
        var windowRect = new DiffWindow.NativeRect { Left = -8, Top = -8, Right = 1928, Bottom = 1040 };
        var workArea = new DiffWindow.NativeRect { Left = 0, Top = 0, Right = 1920, Bottom = 1032 };
        var dpi = new DpiScale(1, 1);

        Assert.Equal(default, DiffWindow.ComputeMaximizedFrameInset(
            WindowState.Normal, WindowStyle.SingleBorderWindow, windowRect, workArea, dpi, 8, 8));
        Assert.Equal(default, DiffWindow.ComputeMaximizedFrameInset(
            WindowState.Minimized, WindowStyle.SingleBorderWindow, windowRect, workArea, dpi, 8, 8));
        Assert.Equal(default, DiffWindow.ComputeMaximizedFrameInset(
            WindowState.Maximized, WindowStyle.None, windowRect, workArea, dpi, 8, 8));
    }

    [Fact]
    public void MaximizedWindowAtStandardDpiCompensatesExactMonitorOverhang()
    {
        var windowRect = new DiffWindow.NativeRect { Left = -8, Top = -8, Right = 1928, Bottom = 1040 };
        var workArea = new DiffWindow.NativeRect { Left = 0, Top = 0, Right = 1920, Bottom = 1032 };
        var dpi = new DpiScale(1, 1);

        var inset = DiffWindow.ComputeMaximizedFrameInset(
            WindowState.Maximized, WindowStyle.SingleBorderWindow, windowRect, workArea, dpi, 8, 8);

        Assert.Equal(new Thickness(8, 8, 8, 8), inset);
    }

    [Fact]
    public void MaximizedWindowAtHighDpiConvertsPhysicalOverhangToDips()
    {
        var windowRect = new DiffWindow.NativeRect { Left = -10, Top = -10, Right = 2570, Bottom = 1400 };
        var workArea = new DiffWindow.NativeRect { Left = 0, Top = 0, Right = 2560, Bottom = 1390 };
        var dpi = new DpiScale(1.25, 1.25);

        var inset = DiffWindow.ComputeMaximizedFrameInset(
            WindowState.Maximized, WindowStyle.SingleBorderWindow, windowRect, workArea, dpi, 10, 10);

        Assert.Equal(new Thickness(8, 8, 8, 8), inset);
    }

    [Fact]
    public void MaximizedWindowOnNegativeCoordinateSecondaryMonitorMeasuresRelativeToWorkArea()
    {
        var windowRect = new DiffWindow.NativeRect { Left = -1928, Top = -8, Right = 8, Bottom = 1048 };
        var workArea = new DiffWindow.NativeRect { Left = -1920, Top = 0, Right = 0, Bottom = 1040 };
        var dpi = new DpiScale(1, 1);

        var inset = DiffWindow.ComputeMaximizedFrameInset(
            WindowState.Maximized, WindowStyle.SingleBorderWindow, windowRect, workArea, dpi, 8, 8);

        Assert.Equal(new Thickness(8, 8, 8, 8), inset);
    }

    [Fact]
    public void MaximizedWindowBeforeWindowPositioningFallsBackToSystemFrameMetrics()
    {
        var emptyRect = default(DiffWindow.NativeRect);
        var dpi = new DpiScale(1.5, 1.5);

        var inset = DiffWindow.ComputeMaximizedFrameInset(
            WindowState.Maximized, WindowStyle.SingleBorderWindow, emptyRect, emptyRect, dpi, 12, 12);

        Assert.Equal(new Thickness(8, 8, 8, 8), inset);
    }
}
