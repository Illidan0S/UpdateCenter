using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Screen = System.Windows.Forms.Screen;

namespace UpdateCenter.Services;

// Keep all desktop coordinates in physical pixels. WPF sizes alone are in DIPs.
internal sealed class DialogPlacement
{
    private readonly Window _window;
    private readonly bool _review;
    private readonly Size _minimum;
    private readonly Size _maximum;
    private readonly IntPtr _handle;
    private bool _moving, _queued, _applying, _closed;

    internal static void Attach(Window window, bool review = false) =>
        window.SourceInitialized += (_, _) => new DialogPlacement(window, review);

    private DialogPlacement(Window window, bool review)
    {
        _window = window;
        _review = review;
        _minimum = new Size(window.MinWidth, window.MinHeight);
        _maximum = new Size(window.MaxWidth, window.MaxHeight);
        _handle = new WindowInteropHelper(window).Handle;
        var source = HwndSource.FromHwnd(_handle);
        if (source is null) return;
        source.AddHook(Hook);
        window.Closed += (_, _) =>
        {
            _closed = true;
            if (!source.IsDisposed) source.RemoveHook(Hook);
        };
        Fit(opening: true);
        // Auto-sized content and the first DPI transition can change the final
        // frame after SourceInitialized. Do not recenter on hide/show or drag.
        window.Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        _window.Loaded -= OnLoaded;
        Fit(opening: true);
    }

    private IntPtr Hook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int getMinMaxInfo = 0x24, enterMove = 0x231, exitMove = 0x232;
        const int displayChanged = 0x7E, settingsChanged = 0x1A, dpiChanged = 0x2E0, positionChanged = 0x47;
        switch (message)
        {
            case getMinMaxInfo when _window.WindowStyle == WindowStyle.None:
                // A borderless maximized HWND must use the work rectangle,
                // including a taskbar on the left or top of a secondary monitor.
                var screen = Screen.FromHandle(hwnd);
                var work = screen.WorkingArea;
                var limits = Marshal.PtrToStructure<MinMaxInfo>(lParam);
                limits.MaxPosition = new(work.Left - screen.Bounds.Left, work.Top - screen.Bounds.Top);
                limits.MaxSize = new(work.Width, work.Height);
                Marshal.StructureToPtr(limits, lParam, false);
                break;
            case enterMove:
                _moving = true;
                break;
            case exitMove:
                _moving = false;
                QueueFit();
                break;
            case positionChanged:
            case displayChanged:
            case settingsChanged:
            case dpiChanged:
                QueueFit();
                break;
        }
        return IntPtr.Zero;
    }

    private void QueueFit()
    {
        if (_closed || _moving || _applying || _queued) return;
        _queued = true;
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _queued = false;
            if (!_closed && !_moving) Fit(opening: false);
        });
    }

    private void Fit(bool opening)
    {
        if (_closed || _window.WindowState == WindowState.Minimized || !GetWindowRect(_handle, out var current)) return;
        var owner = opening && _window.Owner is { WindowState: not WindowState.Minimized } parent
            ? new WindowInteropHelper(parent).Handle : IntPtr.Zero;
        var anchorHandle = owner == IntPtr.Zero ? _handle : owner;
        var area = Screen.FromHandle(anchorHandle).WorkingArea;
        if (area.Width <= 0 || area.Height <= 0) return;
        var work = new Rect(area.Left, area.Top, area.Width, area.Height);
        var anchor = owner != IntPtr.Zero && GetWindowRect(owner, out var parentRect) ? parentRect.Bounds : work;
        var dpi = GetDpiForWindow(anchorHandle);
        var scale = dpi == 0 ? 1 : dpi / 96d;
        _applying = true;
        try
        {
            _window.MinWidth = Math.Min(_minimum.Width, work.Width / scale);
            _window.MinHeight = Math.Min(_minimum.Height, work.Height / scale);
            _window.MaxWidth = Math.Min(_maximum.Width, work.Width / scale);
            _window.MaxHeight = Math.Min(_maximum.Height, work.Height / scale);
            if (_window.WindowState != WindowState.Normal) return;

            var frame = current.Bounds;
            var width = opening && double.IsFinite(_window.Width) ? _window.Width * scale : frame.Width;
            var height = opening && double.IsFinite(_window.Height) ? _window.Height * scale : frame.Height;
            var requested = new Size(Math.Min(width, _window.MaxWidth * scale), Math.Min(height, _window.MaxHeight * scale));
            var min = new Size(_window.MinWidth * scale, _window.MinHeight * scale);
            var fitted = FitPixels(work, opening ? anchor : frame, requested, min, opening, _review);
            if (opening && _window.SizeToContent == SizeToContent.Manual)
            {
                _window.Width = fitted.Width / scale;
                _window.Height = fitted.Height / scale;
            }
            if (fitted == frame) return;
            const uint noZOrder = 0x04, noActivate = 0x10;
            SetWindowPos(_handle, IntPtr.Zero, (int)fitted.X, (int)fitted.Y,
                (int)fitted.Width, (int)fitted.Height, noZOrder | noActivate);
        }
        finally { _applying = false; }
    }

    internal static Rect FitPixels(Rect work, Rect anchor, Size requested, Size min, bool opening, bool review)
    {
        static double Axis(double space, double owner, double desired, double minimum, double fraction) =>
            Math.Min(space, Math.Max(Math.Ceiling(minimum), Math.Min(Math.Round(desired),
                Math.Min(owner, Math.Floor(space * fraction)))));
        double width = Axis(work.Width, opening ? anchor.Width : work.Width, requested.Width, min.Width, opening && review ? .85 : 1);
        double height = Axis(work.Height, opening ? anchor.Height : work.Height, requested.Height, min.Height, opening && review ? .80 : 1);
        double left = opening ? Math.Round(anchor.Left + (anchor.Width - width) / 2) : anchor.Left;
        double top = opening ? Math.Round(anchor.Top + (anchor.Height - height) / 2) : anchor.Top;
        return new Rect(Math.Clamp(left, work.Left, work.Right - width), Math.Clamp(top, work.Top, work.Bottom - height), width, height);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public readonly Rect Bounds => new(Left, Top, Right - Left, Bottom - Top);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public System.Drawing.Point Reserved, MaxSize, MaxPosition, MinTrack, MaxTrack;
    }

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rectangle);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
}
