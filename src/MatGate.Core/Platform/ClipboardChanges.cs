using System.Runtime.InteropServices;

namespace MatGate.Core.Platform;

/// <summary>
/// Whether this computer's clipboard changed, without opening it: a number the system counts up on every copy - Windows'
/// <c>GetClipboardSequenceNumber</c>, macOS' <c>NSPasteboard.generalPasteboard.changeCount</c>. Cheap enough to ask twice a second, so a
/// session hears of a copy at once (as Remote Desktop's own client does) and not only when it gets the focus again.
/// </summary>
public static partial class ClipboardChanges
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    /// <summary>Tests: the number to report instead of the system's.</summary>
    public static Func<long?>? SequenceForTests { get; set; }

    /// <summary>The number of the clipboard's last change; null where the system tells none (then only the focus syncs).</summary>
    public static long? Sequence()
    {
        if (SequenceForTests is { } forTests)
        {
            return forTests();
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                return GetClipboardSequenceNumber();
            }

            if (OperatingSystem.IsMacOS() && objc_getClass("NSPasteboard") is var type && type != IntPtr.Zero)
            {
                var pasteboard = SendPointer(type, sel_registerName("generalPasteboard"));
                return pasteboard == IntPtr.Zero ? null : SendLong(pasteboard, sel_registerName("changeCount"));
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
        }

        return null;
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetClipboardSequenceNumber();

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr objc_getClass(string name);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr sel_registerName(string name);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial IntPtr SendPointer(IntPtr receiver, IntPtr selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial long SendLong(IntPtr receiver, IntPtr selector);
}
