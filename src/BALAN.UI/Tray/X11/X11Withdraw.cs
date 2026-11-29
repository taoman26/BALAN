using System.Runtime.InteropServices;

namespace BALAN.UI.Tray.X11;

/// <summary>
/// ICCCM の「ウィンドウを引っ込める(Withdrawn にする)」手順の後半: 非表示にした後、ルートウィンドウへ合成の
/// UnmapNotify を送る。Avalonia はウィンドウを非表示にするだけで、これを送らない。
/// Enlightenment はこれを受け取るまで枠を残し、最後の中身を写した「抜け殻」が画面に残ってしまう。
/// 標準の手順なので、ほかのウィンドウマネージャでも害はない。
/// </summary>
public static class X11Withdraw
{
    /// <summary>XID のウィンドウについて通知を送る。X に接続できないなどで送れなければ false。</summary>
    public static bool Notify(nint window)
    {
        if (window == 0)
        {
            return false;
        }

        IntPtr display = IntPtr.Zero;
        var buffer = Marshal.AllocHGlobal(X11Native.XEventSize);
        try
        {
            display = X11Native.XOpenDisplay(IntPtr.Zero);
            if (display == IntPtr.Zero)
            {
                return false;
            }

            var root = X11Native.XDefaultRootWindow(display);
            for (var i = 0; i < X11Native.XEventSize; i += 8)
            {
                Marshal.WriteInt64(buffer, i, 0);
            }

            // XUnmapEvent(LP64): type@0, event@32, window@40, from_configure@48。
            Marshal.WriteInt32(buffer, 0, X11Native.UnmapNotify);
            Marshal.WriteInt64(buffer, 32, (long)root);
            Marshal.WriteInt64(buffer, 40, window);
            Marshal.WriteInt32(buffer, 48, 0);
            X11Native.XSendEvent(display, root, false,
                (nint)(X11Native.SubstructureRedirectMask | X11Native.SubstructureNotifyMask), buffer);
            X11Native.XFlush(display);
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
        finally
        {
            if (display != IntPtr.Zero)
            {
                X11Native.XCloseDisplay(display);
            }

            Marshal.FreeHGlobal(buffer);
        }
    }
}
