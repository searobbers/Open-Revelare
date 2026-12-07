using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;

namespace OpenRevelare.Gui.Views;

public partial class MainWindow
{
    private void SetUpMacWindowChrome()
    {
        ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.SystemChrome | ExtendClientAreaChromeHints.OSXThickTitleBar;
        ExtendClientAreaTitleBarHeightHint = 0;
        ExtendClientAreaToDecorationsHint = true;

        // The extra half point at the top balances the one-point bottom border.
        NavigationToolbar.Padding = new Thickness(8, 4.5, 8, 3.5);
        Opened += (_, _) => QueueMacWindowButtonLayout();
        Activated += (_, _) => QueueMacWindowButtonLayout();
        NavigationToolbar.SizeChanged += (_, _) => QueueMacWindowButtonLayout();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty)
                QueueMacWindowButtonLayout();
        };
    }

    private void QueueMacWindowButtonLayout() =>
        Dispatcher.UIThread.Post(LayoutMacWindowButtons, DispatcherPriority.Background);

    private void LayoutMacWindowButtons()
    {
        if (!IsVisible || WindowState == WindowState.FullScreen || NavigationToolbar.Bounds.Height <= 0 ||
            TryGetPlatformHandle() is not { Handle: not 0 } handle)
            return;

        nint window = handle.HandleDescriptor switch
        {
            "NSWindow" => handle.Handle,
            "NSView" => SendObject(handle.Handle, Selector("window")),
            _ => 0,
        };
        if (window == 0) return;
        nint content = SendObject(window, Selector("contentView"));
        if (content == 0) return;

        var bounds = ReadRect(content, Selector("bounds"));
        double centerFromTop = NavigationToolbar.Bounds.Height / 2;
        double centerY = bounds.Origin.Y + (SendBool(content, Selector("isFlipped"))
            ? centerFromTop : bounds.Height - centerFromTop);
        var contentCenter = new CocoaPoint(bounds.Origin.X, centerY);

        // NSWindowButton values for close, minimize and zoom.
        for (nuint kind = 0; kind < 3; kind++)
        {
            nint button = GetStandardWindowButton(window, Selector("standardWindowButton:"), kind);
            if (button == 0) continue;
            nint parent = SendObject(button, Selector("superview"));
            if (parent == 0) continue;

            var frame = ReadRect(button, Selector("frame"));
            double newY = ConvertPoint(parent, Selector("convertPoint:fromView:"), contentCenter, content).Y - frame.Height / 2;
            if (Math.Abs(frame.Origin.Y - newY) > 0.01)
                SetPoint(button, Selector("setFrameOrigin:"), new CocoaPoint(frame.Origin.X, newY));

            if (kind == 0)
            {
                double inset = ConvertPoint(content, Selector("convertPoint:fromView:"), frame.Origin, parent).X - bounds.Origin.X;
                if (inset >= 0 && Math.Abs(NavigationToolbar.Padding.Right - inset) > 0.01)
                {
                    var padding = NavigationToolbar.Padding;
                    NavigationToolbar.Padding = new Thickness(padding.Left, padding.Top, inset, padding.Bottom);
                }
            }
        }
    }

    private static CocoaRect ReadRect(nint receiver, nint selector)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return SendRect(receiver, selector);

        SendRectX64(out var rect, receiver, selector);
        return rect;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct CocoaPoint(double X, double Y);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct CocoaRect(CocoaPoint Origin, double Width, double Height);

    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    [DllImport(ObjC, EntryPoint = "sel_registerName")]
    private static extern nint Selector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint SendObject(nint receiver, nint selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SendBool(nint receiver, nint selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint GetStandardWindowButton(nint window, nint selector, nuint kind);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern CocoaPoint ConvertPoint(nint view, nint selector, CocoaPoint point, nint fromView);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SetPoint(nint receiver, nint selector, CocoaPoint point);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern CocoaRect SendRect(nint receiver, nint selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend_stret")]
    private static extern void SendRectX64(out CocoaRect rect, nint receiver, nint selector);
}
