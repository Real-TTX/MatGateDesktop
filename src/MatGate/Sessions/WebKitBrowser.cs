using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using MatGate.Core.Business;
using MatGate.Core.Infrastructure;
using MatGate.Core.Models;

namespace MatGate.Sessions;

/// <summary>
/// The browser of a website tab on macOS: WKWebView (Safari's engine) as the tab's native view, driven through the Objective-C runtime -
/// no binding library. Address and title are read twice a second; a sign-in cookie (Proxmox) is set by the page's script once it has
/// loaded. HTTP Basic, certificate exceptions and the proxy for "über Matgate" need WebKit delegates this host does not have: WebKit asks
/// the user itself, and a website über Matgate opens on macOS only through "Im Browser öffnen".
/// </summary>
internal sealed class WebKitBrowser : NativeControlHost, IBrowser
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly TaskCompletionSource<IntPtr> _view = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private IntPtr _webView;
    private string _address = "";
    private string _title = "";
    private IReadOnlyList<WebCookie> _cookies = [];
    private bool _cookiesSet;

    public WebKitBrowser()
    {
        _poll.Tick += (_, _) => Poll();
    }

    public event Action<string>? AddressChanged;

    public event Action<string>? TitleChanged;

    public Control Control => this;

    public async Task StartAsync(BrowserOptions options)
    {
        if (options.Proxy is not null)
        {
            throw new BusinessException(T("Websites über einen MatGate-Server zeigt diese App auf dem Mac noch nicht im Tab – „Im Browser öffnen“ geht.", "On the Mac, this app does not show websites through a MatGate server in a tab yet – “Open in browser” works."));
        }

        _cookies = options.Cookies;
        await _view.Task;
        Navigate(options.Start);
        _poll.Start();
    }

    public void Navigate(Uri address)
    {
        if (_webView == IntPtr.Zero)
        {
            return;
        }

        var url = Send(Class("NSURL"), Selector("URLWithString:"), NSString(address.ToString()));
        var request = Send(Class("NSURLRequest"), Selector("requestWithURL:"), url);
        Send(_webView, Selector("loadRequest:"), request);
    }

    public void Back() => Call("goBack");

    public void Forward() => Call("goForward");

    public void Reload() => Call("reload");

    public void Close()
    {
        _poll.Stop();
        Call("stopLoading");
    }

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        var configuration = Send(Send(Class("WKWebViewConfiguration"), Selector("alloc")), Selector("init"));
        _webView = SendRect(Send(WebViewClass(), Selector("alloc")), Selector("initWithFrame:configuration:"), new CGRect(0, 0, 800, 600), configuration);
        _view.TrySetResult(_webView);
        return new PlatformHandle(_webView, "NSView");
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        Close();
        Send(control.Handle, Selector("release"));
        _webView = IntPtr.Zero;
    }

    private void Call(string selector)
    {
        if (_webView != IntPtr.Zero)
        {
            Send(_webView, Selector(selector));
        }
    }

    private void Poll()
    {
        if (_webView == IntPtr.Zero)
        {
            return;
        }

        var url = Send(_webView, Selector("URL"));
        var address = url == IntPtr.Zero ? "" : Text(Send(url, Selector("absoluteString")));
        if (address != _address)
        {
            _address = address;
            AddressChanged?.Invoke(address);
        }

        var title = Text(Send(_webView, Selector("title")));
        if (title != _title)
        {
            _title = title;
            TitleChanged?.Invoke(title);
        }

        // The sign-in cookie: set by the page's own script once it is there, then the page loads again with it.
        if (!_cookiesSet && _cookies.Count > 0 && address.Length > 0 && !IsLoading())
        {
            _cookiesSet = true;
            var script = string.Concat(_cookies.Select(cookie => $"document.cookie={System.Text.Json.JsonSerializer.Serialize($"{cookie.Name}={Uri.EscapeDataString(cookie.Value)}; path={cookie.Path}; secure")};"))
                         + "location.reload();";
            Send(_webView, Selector("evaluateJavaScript:completionHandler:"), NSString(script), IntPtr.Zero);
        }
    }

    private bool IsLoading() => _webView != IntPtr.Zero && SendBool(_webView, Selector("isLoading"));

    // ---- Cmd+C, V, X, A, Z in the page ----
    //
    // WebKit leaves these keys to the Edit menu of the program (copy:, paste: … to the first responder); MatGate has none - one in
    // Avalonia's NativeMenu would take Cmd+C and Cmd+V from Avalonia's own text fields, as its view has no performKeyEquivalent: of its
    // own. So the web view is of a class of its own that does the Edit menu's part while it has the keyboard, and leaves the rest to WebKit.

    private static IntPtr _webViewClass;

    /// <summary>MatGateWebView: WKWebView with Cmd+C, V, X, A, Z (made once a process; WKWebView itself when that fails).</summary>
    private static unsafe IntPtr WebViewClass()
    {
        if (_webViewClass != IntPtr.Zero)
        {
            return _webViewClass;
        }

        var made = objc_getClass("MatGateWebView");
        if (made == IntPtr.Zero && objc_allocateClassPair(Class("WKWebView"), "MatGateWebView", 0) is var type && type != IntPtr.Zero)
        {
            delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, byte> perform = &PerformKeyEquivalent;
            class_addMethod(type, Selector("performKeyEquivalent:"), (IntPtr)perform, "c@:@");
            objc_registerClassPair(type);
            made = type;
        }

        _webViewClass = made == IntPtr.Zero ? Class("WKWebView") : made;
        return _webViewClass;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static byte PerformKeyEquivalent(IntPtr self, IntPtr selector, IntPtr keyEvent)
    {
        // Nothing may leave this method as an exception (it is called by AppKit): what fails goes to WebKit as before.
        try
        {
            if (HasKeyboard(self) && (ulong)Send(keyEvent, Selector("type")) == NSEventTypeKeyDown
                && EditAction((ulong)Send(keyEvent, Selector("modifierFlags")), Text(Send(keyEvent, Selector("charactersIgnoringModifiers")))) is { } action
                && SendBool(Send(Class("NSApplication"), Selector("sharedApplication")), Selector("sendAction:to:from:"), Selector(action), IntPtr.Zero, self))
            {
                return 1;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Warning($"Website tab: a key of the Edit menu failed: {exception.Message}");
        }

        var parent = new ObjCSuper(self, Class("WKWebView"));
        return SendSuper(ref parent, selector, keyEvent);
    }

    private const ulong NSEventTypeKeyDown = 10;

    /// <summary>
    /// The Edit menu's action of a key (NSEvent modifierFlags, charactersIgnoringModifiers): Cmd+C copy:, Cmd+V paste:, Cmd+X cut:,
    /// Cmd+A selectAll:, Cmd+Z undo:, Cmd+Shift+Z redo:; null for every other key.
    /// </summary>
    internal static string? EditAction(ulong modifierFlags, string characters)
    {
        const ulong shift = 1UL << 17, control = 1UL << 18, option = 1UL << 19, command = 1UL << 20;
        if ((modifierFlags & command) == 0 || (modifierFlags & (control | option)) != 0)
        {
            return null;
        }

        var shifted = (modifierFlags & shift) != 0;
        return characters.ToLowerInvariant() switch
        {
            "c" when !shifted => "copy:",
            "v" when !shifted => "paste:",
            "x" when !shifted => "cut:",
            "a" when !shifted => "selectAll:",
            "z" => shifted ? "redo:" : "undo:",
            _ => null,
        };
    }

    // Whether the page has the keyboard: the web view, or a view in it, is the window's first responder (the method is asked of every view).
    private static bool HasKeyboard(IntPtr view)
    {
        var window = Send(view, Selector("window"));
        var responder = window == IntPtr.Zero ? IntPtr.Zero : Send(window, Selector("firstResponder"));
        return responder == view
            || (responder != IntPtr.Zero && SendBool(responder, Selector("isKindOfClass:"), Class("NSView"))
                && SendBool(responder, Selector("isDescendantOf:"), view));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjCSuper(IntPtr receiver, IntPtr superClass)
    {
        public IntPtr Receiver = receiver;
        public IntPtr SuperClass = superClass;
    }

    [DllImport(ObjC)]
    private static extern IntPtr objc_allocateClassPair(IntPtr superclass, string name, nint extraBytes);

    [DllImport(ObjC)]
    private static extern void objc_registerClassPair(IntPtr type);

    [DllImport(ObjC)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool class_addMethod(IntPtr type, IntPtr selector, IntPtr implementation, string types);

    [DllImport(ObjC, EntryPoint = "objc_msgSendSuper")]
    private static extern byte SendSuper(ref ObjCSuper parent, IntPtr selector, IntPtr argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SendBool(IntPtr receiver, IntPtr selector, IntPtr argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SendBool(IntPtr receiver, IntPtr selector, IntPtr first, IntPtr second, IntPtr third);

    private static IntPtr NSString(string text)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text + "\0");
        var pointer = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, pointer, bytes.Length);
            return Send(Class("NSString"), Selector("stringWithUTF8String:"), pointer);
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
        }
    }

    private static string Text(IntPtr nsString) =>
        nsString == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(Send(nsString, Selector("UTF8String"))) ?? "";

    private static IntPtr Class(string name) => objc_getClass(name);

    private static IntPtr Selector(string name) => sel_registerName(name);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct CGRect(double X, double Y, double Width, double Height);

    [DllImport(ObjC)]
    private static extern IntPtr objc_getClass(string name);

    [DllImport(ObjC)]
    private static extern IntPtr sel_registerName(string name);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector, IntPtr argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector, IntPtr first, IntPtr second);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SendBool(IntPtr receiver, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendRect(IntPtr receiver, IntPtr selector, CGRect rect, IntPtr argument);
}
