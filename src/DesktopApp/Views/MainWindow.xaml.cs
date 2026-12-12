using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AndroidXYD.DesktopApp.ViewModels;

namespace AndroidXYD.DesktopApp.Views;

public partial class MainWindow : Window
{
    private const uint WM_DROPFILES = 0x0233;
    private const uint WM_COPYDATA = 0x004A;
    private const uint WM_COPYGLOBALDATA = 0x0049;
    private const uint MSGFLT_ALLOW = 1;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

    private HwndSource? _hwndSource;
    private MainViewModel? _subscribedVm;
    private DetachedEmulatorWindow? _detachedWindow;
    private IntPtr _pendingDetachedHwnd;
    private IntPtr _lastAttachedHwnd;

    private WindowState _previousState = WindowState.Normal;
    private WindowStyle _previousStyle = WindowStyle.SingleBorderWindow;
    private ResizeMode _previousResizeMode = ResizeMode.CanResize;
    private Rect _previousBounds;
    private bool _hasSavedFullscreenRestoreState;

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            _hwndSource = source;
            var hwnd = source.Handle;
            ChangeWindowMessageFilterEx(hwnd, WM_DROPFILES, MSGFLT_ALLOW, IntPtr.Zero);
            ChangeWindowMessageFilterEx(hwnd, WM_COPYDATA, MSGFLT_ALLOW, IntPtr.Zero);
            ChangeWindowMessageFilterEx(hwnd, WM_COPYGLOBALDATA, MSGFLT_ALLOW, IntPtr.Zero);
            DragAcceptFiles(hwnd, true);
            source.AddHook(WndProc);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_DROPFILES && DataContext is MainViewModel vm)
        {
            uint count = DragQueryFile(wParam, 0xFFFFFFFF, null, 0);
            var files = new List<string>((int)count);
            for (uint i = 0; i < count; i++)
            {
                uint len = DragQueryFile(wParam, i, null, 0);
                var sb = new StringBuilder((int)len + 1);
                DragQueryFile(wParam, i, sb, (uint)sb.Capacity);
                files.Add(sb.ToString());
            }
            DragFinish(wParam);
            handled = true;
            if (files.Count > 0)
            {
                _ = Dispatcher.InvokeAsync(() => HandleDroppedPathsSafelyAsync(vm, files.ToArray()));
            }
        }
        return IntPtr.Zero;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        UnsubscribeViewModel();

        if (e.NewValue is MainViewModel newVm)
        {
            _subscribedVm = newVm;
            newVm.AttachEmulatorRequested += OnAttachEmulatorRequested;
            newVm.DetachEmulatorRequested += OnDetachEmulatorRequested;
            newVm.FullscreenToggled += OnFullscreenToggled;
            newVm.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void UnsubscribeViewModel()
    {
        if (_subscribedVm is null) return;
        _subscribedVm.AttachEmulatorRequested -= OnAttachEmulatorRequested;
        _subscribedVm.DetachEmulatorRequested -= OnDetachEmulatorRequested;
        _subscribedVm.FullscreenToggled -= OnFullscreenToggled;
        _subscribedVm.PropertyChanged -= OnViewModelPropertyChanged;
        _subscribedVm = null;
    }

    private void OnAttachEmulatorRequested(object? sender, IntPtr hwnd)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => HandleAttachEmulator(hwnd));
            return;
        }

        HandleAttachEmulator(hwnd);
    }

    private void HandleAttachEmulator(IntPtr hwnd)
    {
        _pendingDetachedHwnd = IntPtr.Zero;

        if (_detachedWindow is not null)
        {
            var redockedHwnd = _detachedWindow.PrepareForRedock();
            _detachedWindow = null;
            if (hwnd == IntPtr.Zero && redockedHwnd != IntPtr.Zero)
            {
                hwnd = redockedHwnd;
            }
        }

        var vm = _subscribedVm ?? DataContext as MainViewModel;
        if (hwnd != IntPtr.Zero && vm?.IsAndroidRunning == true)
        {
            _lastAttachedHwnd = hwnd;
            EmulatorHostControl.AttachEmulatorWindow(hwnd);
            Dispatcher.InvokeAsync(() => EmulatorHostControl.SyncBounds(), DispatcherPriority.Loaded);
        }
    }

    private void OnDetachEmulatorRequested(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(HandleDetachEmulator);
            return;
        }

        HandleDetachEmulator();
    }

    private void HandleDetachEmulator()
    {
        if (_detachedWindow is not null)
        {
            _detachedWindow.ForceCloseWithoutRedock();
            _detachedWindow = null;
        }

        var detachedHwnd = EmulatorHostControl.DetachEmulatorWindow(showAsStandalone: false);
        var vm = _subscribedVm ?? DataContext as MainViewModel;
        if (detachedHwnd != IntPtr.Zero)
        {
            _pendingDetachedHwnd = detachedHwnd;
            _lastAttachedHwnd = detachedHwnd;
        }
        else if (_lastAttachedHwnd != IntPtr.Zero)
        {
            _pendingDetachedHwnd = _lastAttachedHwnd;
        }
        else
        {
            _pendingDetachedHwnd = vm?.GetActiveEmulatorWindowHandle() ?? IntPtr.Zero;
        }

        if (vm is not null && (!vm.IsAndroidRunning || vm.IsAndroidTransitioning))
        {
            _pendingDetachedHwnd = IntPtr.Zero;
            if (!vm.IsAndroidRunning)
            {
                _lastAttachedHwnd = IntPtr.Zero;
            }
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        if (e.PropertyName == nameof(MainViewModel.IsAndroidRunning) && !vm.IsAndroidRunning)
        {
            _pendingDetachedHwnd = IntPtr.Zero;
            _lastAttachedHwnd = IntPtr.Zero;
            if (_detachedWindow is not null)
            {
                _detachedWindow.ForceCloseWithoutRedock();
                _detachedWindow = null;
            }
            return;
        }

        if (e.PropertyName == nameof(MainViewModel.IsEmulatorDetached))
        {
            if (vm.IsEmulatorDetached && vm.IsAndroidRunning)
            {
                var hwnd = _pendingDetachedHwnd != IntPtr.Zero
                    ? _pendingDetachedHwnd
                    : (_lastAttachedHwnd != IntPtr.Zero ? _lastAttachedHwnd : vm.GetActiveEmulatorWindowHandle());
                _pendingDetachedHwnd = IntPtr.Zero;

                if (_detachedWindow is null)
                {
                    _detachedWindow = new DetachedEmulatorWindow { DataContext = vm };
                    _detachedWindow.Closed += OnDetachedWindowClosed;
                    _detachedWindow.Show();
                }
                else
                {
                    _detachedWindow.Activate();
                }

                if (hwnd != IntPtr.Zero)
                {
                    _detachedWindow.AttachEmulator(hwnd);
                }
            }
            else if (!vm.IsEmulatorDetached)
            {
                _pendingDetachedHwnd = IntPtr.Zero;
            }
        }
    }

    private void OnDetachedWindowClosed(object? sender, EventArgs e)
    {
        if (sender is DetachedEmulatorWindow win)
        {
            win.Closed -= OnDetachedWindowClosed;
            if (ReferenceEquals(_detachedWindow, win))
            {
                _detachedWindow = null;
            }
        }
    }

    private void OnFullscreenToggled(object? sender, bool isFullscreen)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => ApplyFullscreenState(isFullscreen));
            return;
        }

        ApplyFullscreenState(isFullscreen);
    }

    private void ApplyFullscreenState(bool isFullscreen)
    {
        if (isFullscreen)
        {
            if (!_hasSavedFullscreenRestoreState)
            {
                _previousState = WindowState;
                _previousStyle = WindowStyle;
                _previousResizeMode = ResizeMode;
                _previousBounds = WindowState == WindowState.Maximized
                    ? RestoreBounds
                    : new Rect(Left, Top, Width, Height);
                _hasSavedFullscreenRestoreState = true;
            }

            if (WindowState == WindowState.Maximized)
            {
                var monitorBoundsDip = GetCurrentMonitorBoundsInDip();
                WindowState = WindowState.Normal;
                if (monitorBoundsDip.HasValue)
                {
                    var rect = monitorBoundsDip.Value;
                    Left = rect.Left + 24;
                    Top = rect.Top + 24;
                    Width = Math.Min(Math.Max(MinWidth, Width), Math.Max(MinWidth, rect.Width - 48));
                    Height = Math.Min(Math.Max(MinHeight, Height), Math.Max(MinHeight, rect.Height - 48));
                }
            }

            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowStyle = _previousStyle;
            ResizeMode = _previousResizeMode;

            if (_previousState == WindowState.Maximized)
            {
                WindowState = WindowState.Normal;
                WindowState = WindowState.Maximized;
            }
            else
            {
                WindowState = WindowState.Normal;
                if (_previousBounds.Width > 0 && _previousBounds.Height > 0)
                {
                    Left = _previousBounds.Left;
                    Top = _previousBounds.Top;
                    Width = _previousBounds.Width;
                    Height = _previousBounds.Height;
                }
            }

            _hasSavedFullscreenRestoreState = false;
        }

        Dispatcher.InvokeAsync(() => EmulatorHostControl.SyncBounds(), DispatcherPriority.Loaded);
    }

    private Rect? GetCurrentMonitorBoundsInDip()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return null;

        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero) return null;

        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info)) return null;

        var matrix = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var topLeft = matrix.Transform(new Point(info.rcMonitor.Left, info.rcMonitor.Top));
        var bottomRight = matrix.Transform(new Point(info.rcMonitor.Right, info.rcMonitor.Bottom));
        return new Rect(topLeft, bottomRight);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is MainViewModel vm && vm.IsAndroidFullscreen)
        {
            if (vm.ToggleAndroidFullscreenCommand.CanExecute(null))
            {
                vm.ToggleAndroidFullscreenCommand.Execute(null);
            }
            e.Handled = true;
            return;
        }

        base.OnPreviewKeyDown(e);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) return;

        if (_detachedWindow is not null)
        {
            _detachedWindow.ForceCloseWithoutRedock();
            _detachedWindow = null;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }

        DataContextChanged -= OnDataContextChanged;
        UnsubscribeViewModel();

        if (_detachedWindow is not null)
        {
            _detachedWindow.ForceCloseWithoutRedock();
            _detachedWindow = null;
        }

        if (EmulatorHostControl.IsAttached)
        {
            EmulatorHostControl.DetachEmulatorWindow(showAsStandalone: false);
        }

        base.OnClosed(e);
    }

    private void DropZone_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void DropZone_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && DataContext is MainViewModel vm)
        {
            e.Handled = true;
            await HandleDroppedPathsSafelyAsync(vm, files);
        }
    }

    private static async Task HandleDroppedPathsSafelyAsync(MainViewModel vm, string[] files)
    {
        try
        {
            await vm.HandleDroppedPathsAsync(files);
        }
        catch (Exception ex)
        {
            vm.StatusMessage = $"File drop failed: {ex.Message}";
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void DragAcceptFiles(IntPtr hWnd, bool fAccept);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFile(IntPtr hDrop, uint iFile, StringBuilder? lpszFile, uint cch);

    [DllImport("shell32.dll")]
    private static extern void DragFinish(IntPtr hDrop);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ChangeWindowMessageFilterEx(IntPtr hWnd, uint message, uint action, IntPtr pChangeFilterStruct);
}
