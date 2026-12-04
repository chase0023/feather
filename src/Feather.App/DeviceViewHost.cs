using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Feather.App;

/// <summary>
/// Hosts the scrcpy window as a child of the WPF window. scrcpy stays a separate process,
/// so its decoder and display are not charged to Feather's managed memory.
/// </summary>
public sealed class DeviceViewHost : HwndHost
{
    private const int GwlStyle = -16;
    private const long WsChild = 0x40000000L;
    private const long WsPopup = unchecked((long)0x80000000);
    private const long WsCaption = 0x00C00000L;
    private const long WsThickFrame = 0x00040000L;
    private const long WsMinimizeBox = 0x00020000L;
    private const long WsMaximizeBox = 0x00010000L;
    private const long WsSysMenu = 0x00080000L;
    private const long WsVisible = 0x10000000L;
    private const long WsClipChildren = 0x02000000L;
    private const long WsClipSiblings = 0x04000000L;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;
    private const uint SwpShowWindow = 0x0040;

    private IntPtr _host;
    private IntPtr _child;
    private bool _embedded;

    public void Attach(IntPtr childWindow)
    {
        _child = childWindow;
        ApplyEmbedding();
    }

    public void Clear()
    {
        _child = IntPtr.Zero;
        _embedded = false;
    }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        _host = CreateWindowEx(
            0,
            "static",
            string.Empty,
            WsChild | WsVisible | WsClipChildren | WsClipSiblings,
            0, 0, 1, 1,
            hwndParent.Handle,
            IntPtr.Zero,
            IntPtr.Zero,
            IntPtr.Zero);

        if (_host == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create the device host window.");
        }

        ApplyEmbedding();
        return new HandleRef(this, _host);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        _child = IntPtr.Zero;
        _host = IntPtr.Zero;
        _embedded = false;
        if (hwnd.Handle != IntPtr.Zero) DestroyWindow(hwnd.Handle);
    }

    protected override void OnWindowPositionChanged(System.Windows.Rect rcBoundingBox)
    {
        base.OnWindowPositionChanged(rcBoundingBox);

        if (_host == IntPtr.Zero) return;
        MoveWindow(
            _host,
            0,
            0,
            Math.Max(1, (int)rcBoundingBox.Width),
            Math.Max(1, (int)rcBoundingBox.Height),
            true);

        ApplyEmbedding();
        ResizeChild();
    }

    private void ApplyEmbedding()
    {
        if (_host == IntPtr.Zero || _child == IntPtr.Zero || _embedded) return;

        GetClientRect(_host, out var initialBounds);
        if (initialBounds.Right - initialBounds.Left < 2 || initialBounds.Bottom - initialBounds.Top < 2)
        {
            // Embedding into a 1x1 host makes scrcpy divide by zero. Wait for layout.
            return;
        }

        var style = GetWindowLongPtr(_child, GwlStyle).ToInt64();
        style &= ~(WsPopup | WsCaption | WsThickFrame | WsMinimizeBox | WsMaximizeBox | WsSysMenu);
        style |= WsChild | WsVisible | WsClipChildren;
        SetWindowLongPtr(_child, GwlStyle, new IntPtr(style));

        SetParent(_child, _host);

        GetClientRect(_host, out var bounds);
        SetWindowPos(
            _child,
            IntPtr.Zero,
            0,
            0,
            Math.Max(1, bounds.Right - bounds.Left),
            Math.Max(1, bounds.Bottom - bounds.Top),
            SwpNoZOrder | SwpNoActivate | SwpFrameChanged | SwpShowWindow);

        SetFocus(_child);
        _embedded = true;
    }

    private void ResizeChild()
    {
        if (_host == IntPtr.Zero || _child == IntPtr.Zero) return;
        GetClientRect(_host, out var bounds);
        SetWindowPos(
            _child,
            IntPtr.Zero,
            0,
            0,
            Math.Max(1, bounds.Right - bounds.Left),
            Math.Max(1, bounds.Bottom - bounds.Top),
            SwpNoZOrder | SwpNoActivate | SwpShowWindow);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        int exStyle,
        string className,
        string windowName,
        long style,
        int x,
        int y,
        int width,
        int height,
        IntPtr parent,
        IntPtr menu,
        IntPtr instance,
        IntPtr parameter);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetParent(IntPtr child, IntPtr parent);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool MoveWindow(IntPtr hwnd, int x, int y, int width, int height, bool repaint);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
}
