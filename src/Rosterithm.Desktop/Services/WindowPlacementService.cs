using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Rosterithm.Desktop.Services;

/// <summary>
/// Keeps every window inside the current monitor work area (taskbar excluded) with a safe margin,
/// clamps oversized windows and centers them within the work area or over the owner.
/// </summary>
public static class WindowPlacementService
{
    private const uint MonitorDefaultToNearest = 2;
    private const double PreferredMargin = 24;
    private const double MinimumMargin = 8;
    private const double MinUsableWidth = 240;
    private const double MinUsableHeight = 180;

    private static readonly RoutedEventHandler LoadedHandler = OnWindowLoaded;

    static WindowPlacementService()
    {
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, LoadedHandler);
    }

    public static void EnsureInitialized()
    {
        // Touching the type runs the static constructor and registers the class handler.
    }

    public static WindowBounds ComputeBounds(
        Rect workArea,
        double desiredWidth,
        double desiredHeight,
        double minWidth,
        double minHeight,
        Rect? ownerBounds = null
    )
    {
        var margin = Math.Clamp(Math.Min(workArea.Width, workArea.Height) * 0.035, MinimumMargin, PreferredMargin);
        var availableWidth = Math.Max(MinUsableWidth, workArea.Width - margin * 2);
        var availableHeight = Math.Max(MinUsableHeight, workArea.Height - margin * 2);

        var width = Math.Clamp(desiredWidth, Math.Min(minWidth, availableWidth), availableWidth);
        var height = Math.Clamp(desiredHeight, Math.Min(minHeight, availableHeight), availableHeight);

        double left;
        double top;
        if (ownerBounds is Rect owner)
        {
            left = owner.Left + (owner.Width - width) / 2;
            top = owner.Top + (owner.Height - height) / 2;
        }
        else
        {
            left = workArea.Left + (workArea.Width - width) / 2;
            top = workArea.Top + (workArea.Height - height) / 2;
        }

        left = Math.Clamp(
            left,
            workArea.Left + margin,
            Math.Max(workArea.Left + margin, workArea.Right - margin - width)
        );
        top = Math.Clamp(
            top,
            workArea.Top + margin,
            Math.Max(workArea.Top + margin, workArea.Bottom - margin - height)
        );

        return new WindowBounds(width, height, left, top, margin, availableWidth, availableHeight);
    }

    private static void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Window window)
        {
            FitToWorkArea(window);
        }
    }

    public static void FitToWorkArea(Window window)
    {
        if (window.WindowState != WindowState.Normal)
        {
            return;
        }

        try
        {
            var workArea = GetWorkArea(window);
            if (workArea.Width <= 0 || workArea.Height <= 0)
            {
                return;
            }

            var margin = Math.Clamp(Math.Min(workArea.Width, workArea.Height) * 0.035, MinimumMargin, PreferredMargin);
            var availableWidth = Math.Max(MinUsableWidth, workArea.Width - margin * 2);
            var availableHeight = Math.Max(MinUsableHeight, workArea.Height - margin * 2);

            // Respect explicit MaxWidth/MaxHeight declared in XAML, but never exceed the work area.
            if (!double.IsNaN(window.MaxWidth) && window.MaxWidth > 0)
            {
                availableWidth = Math.Min(availableWidth, window.MaxWidth);
            }

            if (!double.IsNaN(window.MaxHeight) && window.MaxHeight > 0)
            {
                availableHeight = Math.Min(availableHeight, window.MaxHeight);
            }

            window.MinWidth = Math.Min(window.MinWidth, availableWidth);
            window.MinHeight = Math.Min(window.MinHeight, availableHeight);
            window.MaxWidth = availableWidth;
            window.MaxHeight = availableHeight;

            var sizeToContentWidth = window.SizeToContent is SizeToContent.Width or SizeToContent.WidthAndHeight;
            var sizeToContentHeight = window.SizeToContent is SizeToContent.Height or SizeToContent.WidthAndHeight;

            if (!sizeToContentWidth)
            {
                var currentWidth = double.IsNaN(window.Width) ? window.ActualWidth : window.Width;
                window.Width = Math.Clamp(currentWidth, window.MinWidth, availableWidth);
            }

            if (!sizeToContentHeight)
            {
                var currentHeight = double.IsNaN(window.Height) ? window.ActualHeight : window.Height;
                window.Height = Math.Clamp(currentHeight, window.MinHeight, availableHeight);
            }

            window.UpdateLayout();

            var desiredWidth = sizeToContentWidth
                ? Math.Min(window.ActualWidth > 0 ? window.ActualWidth : window.MinWidth, availableWidth)
                : window.Width;
            var desiredHeight = sizeToContentHeight
                ? Math.Min(window.ActualHeight > 0 ? window.ActualHeight : window.MinHeight, availableHeight)
                : window.Height;

            Rect? ownerBounds = null;
            if (
                window.WindowStartupLocation == WindowStartupLocation.CenterOwner
                && window.Owner is { IsVisible: true } owner
            )
            {
                ownerBounds = new Rect(owner.Left, owner.Top, owner.ActualWidth, owner.ActualHeight);
            }

            var bounds = ComputeBounds(
                workArea,
                desiredWidth,
                desiredHeight,
                window.MinWidth,
                window.MinHeight,
                ownerBounds
            );

            if (!sizeToContentWidth)
            {
                window.Width = bounds.Width;
            }

            if (!sizeToContentHeight)
            {
                window.Height = bounds.Height;
            }

            window.Left = bounds.Left;
            window.Top = bounds.Top;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Window placement must never prevent a dialog from opening.
        }
    }

    private static Rect GetWorkArea(Window window)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle != IntPtr.Zero)
            {
                var monitor = MonitorFromWindow(handle, MonitorDefaultToNearest);
                if (monitor != IntPtr.Zero)
                {
                    var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
                    if (GetMonitorInfo(monitor, ref info))
                    {
                        var dpi = VisualTreeHelper.GetDpi(window);
                        var scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1;
                        var scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1;
                        return new Rect(
                            info.Work.Left / scaleX,
                            info.Work.Top / scaleY,
                            Math.Max(1, info.Work.Right - info.Work.Left) / scaleX,
                            Math.Max(1, info.Work.Bottom - info.Work.Top) / scaleY
                        );
                    }
                }
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Fall through to WPF's primary work area.
        }

        return SystemParameters.WorkArea;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }
}

public readonly record struct WindowBounds(
    double Width,
    double Height,
    double Left,
    double Top,
    double Margin,
    double AvailableWidth,
    double AvailableHeight
);
