using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace AndroidXYD.DesktopApp.Controls;

/// <summary>
/// Docks the native Android Emulator window seamlessly inside a WPF viewport slot
/// using GWLP_HWNDPARENT ownership and screen-coordinate synchronization so
/// QEMU/Vulkan gfxstream never loses its swapchain or flashes white.
/// </summary>
public sealed class EmbeddedEmulatorHost : Border
{
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const int GWLP_HWNDPARENT = -8;

    private const int WS_VISIBLE = 0x10000000;
    private const int WS_CAPTION = 0x00C00000;
    private const int WS_THICKFRAME = 0x00040000;
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_OVERLAPPEDWINDOW = 0x00CF0000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_APPWINDOW = 0x00040000;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const int SW_HIDE = 0;
    private const int SW_SHOWNOACTIVATE = 4;

    private IntPtr _emulatorHwnd;
    private int _originalStyle;
    private int _originalExStyle;
    private Window? _ownerWindow;

    public bool IsAttached => EnsureValidEmulatorHwnd();

    public EmbeddedEmulatorHost()
    {
        Loaded += OnHostLoaded;
        Unloaded += OnHostUnloaded;
        SizeChanged += OnHostSizeChanged;
        IsVisibleChanged += OnHostIsVisibleChanged;
    }

    public void AttachEmulatorWindow(IntPtr emulatorHwnd)
    {
        if (emulatorHwnd == IntPtr.Zero || !IsWindow(emulatorHwnd)) return;

        HookOwnerWindow();
        HideCompanionToolWindows(emulatorHwnd);

        if (_emulatorHwnd != emulatorHwnd)
        {
            _emulatorHwnd = emulatorHwnd;
            _originalStyle = GetWindowLong(emulatorHwnd, GWL_STYLE);
            _originalExStyle = GetWindowLong(emulatorHwnd, GWL_EXSTYLE);

            int newStyle = (_originalStyle & ~(WS_CAPTION | WS_THICKFRAME)) | WS_POPUP | WS_VISIBLE;
            int newExStyle = (_originalExStyle & ~WS_EX_APPWINDOW) | WS_EX_TOOLWINDOW;

            SetWindowLong(emulatorHwnd, GWL_STYLE, newStyle);
            SetWindowLong(emulatorHwnd, GWL_EXSTYLE, newExStyle);

            ApplyOwnerHwnd(emulatorHwnd);
        }

        SyncEmulatorBounds();
    }

    public IntPtr DetachEmulatorWindow(bool showAsStandalone = true)
    {
        if (!EnsureValidEmulatorHwnd()) return IntPtr.Zero;

        var hwnd = _emulatorHwnd;
        _emulatorHwnd = IntPtr.Zero;

        SetWindowLongPtr(hwnd, GWLP_HWNDPARENT, IntPtr.Zero);
        int restoredStyle = _originalStyle != 0 ? _originalStyle : WS_OVERLAPPEDWINDOW;
        int restoredExStyle = _originalExStyle != 0 ? _originalExStyle : WS_EX_APPWINDOW;

        if (showAsStandalone)
        {
            SetWindowLong(hwnd, GWL_STYLE, restoredStyle | WS_VISIBLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, restoredExStyle);
            SetWindowPos(hwnd, IntPtr.Zero, 100, 100, 460, 820,
                SWP_NOZORDER | SWP_FRAMECHANGED | SWP_SHOWWINDOW);
        }
        else
        {
            ShowWindow(hwnd, SW_HIDE);
            SetWindowLong(hwnd, GWL_STYLE, restoredStyle & ~WS_VISIBLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, restoredExStyle);
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }

        return hwnd;
    }

    public void SyncBounds() => SyncEmulatorBounds();

    private void OnHostLoaded(object sender, RoutedEventArgs e)
    {
        HookOwnerWindow();
        if (EnsureValidEmulatorHwnd())
        {
            Dispatcher.InvokeAsync(SyncEmulatorBounds, DispatcherPriority.Loaded);
        }
    }

    private void OnHostUnloaded(object sender, RoutedEventArgs e)
    {
        HideWhenNotVisible();
    }

    private void OnHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        SyncEmulatorBounds();
    }

    private void OnHostIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            Dispatcher.InvokeAsync(SyncEmulatorBounds, DispatcherPriority.Loaded);
        }
        else
        {
            HideWhenNotVisible();
        }
    }

    private void HookOwnerWindow()
    {
        var win = Window.GetWindow(this);
        if (win is null || ReferenceEquals(win, _ownerWindow)) return;

        UnhookOwnerWindow();

        _ownerWindow = win;
        _ownerWindow.LocationChanged += OnOwnerWindowLocationChanged;
        _ownerWindow.SizeChanged += OnOwnerWindowSizeChanged;
        _ownerWindow.StateChanged += OnOwnerWindowStateChanged;
        _ownerWindow.Closed += OnOwnerWindowClosed;

        if (EnsureValidEmulatorHwnd())
        {
            ApplyOwnerHwnd(_emulatorHwnd);
        }
    }

    private void UnhookOwnerWindow()
    {
        if (_ownerWindow is null) return;

        _ownerWindow.LocationChanged -= OnOwnerWindowLocationChanged;
        _ownerWindow.SizeChanged -= OnOwnerWindowSizeChanged;
        _ownerWindow.StateChanged -= OnOwnerWindowStateChanged;
        _ownerWindow.Closed -= OnOwnerWindowClosed;
        _ownerWindow = null;
    }

    private void OnOwnerWindowLocationChanged(object? sender, EventArgs e) => SyncEmulatorBounds();

    private void OnOwnerWindowSizeChanged(object sender, SizeChangedEventArgs e) => SyncEmulatorBounds();

    private void OnOwnerWindowStateChanged(object? sender, EventArgs e)
    {
        if (_ownerWindow is not null && _ownerWindow.WindowState == WindowState.Minimized)
        {
            HideWhenNotVisible();
        }
        else
        {
            SyncEmulatorBounds();
        }
    }

    private void OnOwnerWindowClosed(object? sender, EventArgs e)
    {
        UnhookOwnerWindow();
    }

    private void ApplyOwnerHwnd(IntPtr emulatorHwnd)
    {
        if (_ownerWindow is null) return;
        var ownerHwnd = new WindowInteropHelper(_ownerWindow).Handle;
        if (ownerHwnd != IntPtr.Zero)
        {
            SetWindowLongPtr(emulatorHwnd, GWLP_HWNDPARENT, ownerHwnd);
        }
    }

    private bool EnsureValidEmulatorHwnd()
    {
        if (_emulatorHwnd == IntPtr.Zero) return false;
        if (IsWindow(_emulatorHwnd)) return true;

        _emulatorHwnd = IntPtr.Zero;
        return false;
    }

    private void HideWhenNotVisible()
    {
        if (EnsureValidEmulatorHwnd())
        {
            ShowWindow(_emulatorHwnd, SW_HIDE);
        }
    }

    private void SyncEmulatorBounds()
    {
        if (!EnsureValidEmulatorHwnd())
        {
            return;
        }

        if (!IsVisible)
        {
            HideWhenNotVisible();
            return;
        }

        if (ActualWidth < 10 || ActualHeight < 10)
        {
            return;
        }

        if (_ownerWindow is null || _ownerWindow.WindowState == WindowState.Minimized)
        {
            HideWhenNotVisible();
            return;
        }

        try
        {
            var source = PresentationSource.FromVisual(this);
            if (source?.CompositionTarget is null) return;

            var topLeft = PointToScreen(new Point(0, 0));
            double dpiX = source.CompositionTarget.TransformToDevice.M11;
            double dpiY = source.CompositionTarget.TransformToDevice.M22;

            int x = (int)Math.Round(topLeft.X);
            int y = (int)Math.Round(topLeft.Y);
            int w = Math.Max(1, (int)Math.Round(ActualWidth * dpiX));
            int h = Math.Max(1, (int)Math.Round(ActualHeight * dpiY));

            ShowWindow(_emulatorHwnd, SW_SHOWNOACTIVATE);
            SetWindowPos(_emulatorHwnd, IntPtr.Zero, x, y, w, h,
                SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_SHOWWINDOW);
        }
        catch
        {
            // Ignore transient visual-tree disconnect during tab/window transitions
        }
    }

    private static void HideCompanionToolWindows(IntPtr mainEmulatorHwnd)
    {
        if (!IsWindow(mainEmulatorHwnd)) return;

        GetWindowThreadProcessId(mainEmulatorHwnd, out uint targetPid);
        if (targetPid == 0) return;

        EnumWindows((hwnd, lParam) =>
        {
            if (hwnd == mainEmulatorHwnd || !IsWindowVisible(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == targetPid)
            {
                ShowWindow(hwnd, SW_HIDE);
            }
            return true;
        }, IntPtr.Zero);
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
}
