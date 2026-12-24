using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Ventrail.Views;

/// <summary>
/// Flashes the taskbar button a few times, the usual Windows way for a program in the background to
/// say it has something to show. It never takes the focus away from what the user is doing.
/// </summary>
internal static class TaskbarFlash
{
    private const uint TaskbarButton = 0x2, UntilOpened = 0xC;

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public IntPtr Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    public static void Show(Window window)
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || window.IsActive)
        {
            return;   // not on screen yet, or already in front
        }
        var info = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = handle, Flags = TaskbarButton | UntilOpened, Count = 3 };
        FlashWindowEx(ref info);
    }
}
