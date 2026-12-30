// LinuxWebView 1 – a copy from MatLauncher tools/linux/LinuxWebView.cs (docs/LINUX.md); the same in every app, only the namespace differs
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.Platform;
using Avalonia.Threading;

namespace MatGate.Sessions;

/// <summary>A cookie the page starts with.</summary>
internal sealed record LinuxWebCookie(string Name, string Value, string Domain, string Path, bool IsSecure);

/// <summary>What a <see cref="LinuxWebView"/> is given before its first page. Its calls come on the thread of GTK.</summary>
internal sealed record LinuxWebOptions(string DataFolder)
{
    /// <summary>Runs in every page before its own scripts.</summary>
    public string StartScript { get; init; } = "";

    public string? Proxy { get; init; }

    public bool IgnoreCertificates { get; init; }

    /// <summary>"https://nas.local:8123": the one address whose self-signed certificate is accepted.</summary>
    public string CertificateOrigin { get; init; } = "";

    public bool IsDeveloper { get; init; }

    /// <summary>The sign-in of the web server (HTTP Basic), asked once per page.</summary>
    public Func<(string UserName, string Password)?>? Credentials { get; init; }

    public IReadOnlyList<LinuxWebCookie> Cookies { get; init; } = [];

    /// <summary>An address the view shall not show itself (null: all are fine): it is given here and opens elsewhere.</summary>
    public Func<Uri, bool>? OpensOutside { get; init; }
}

/// <summary>
/// WebKitGTK (libwebkit2gtk-4.1) in a control, without a binding library: a GTK window whose X11 window Avalonia takes into its own. GTK runs on
/// a thread of its own; it is told to use X11, also on Wayland (XWayland, like Avalonia itself).
/// </summary>
internal sealed unsafe class LinuxWebView : NativeControlHost
{
    private const string Gtk = "libgtk-3.so.0", Gdk = "libgdk-3.so.0", GObject = "libgobject-2.0.so.0", GLib = "libglib-2.0.so.0", WebKit = "libwebkit2gtk-4.1.so.0", Soup = "libsoup-3.0.so.0", X11 = "libX11.so.6";

    private static readonly ConcurrentQueue<Action> Work = new();
    private static readonly Lazy<string?> Problem = new(StartGtk);
    private static readonly ConcurrentDictionary<nuint, bool> Pages = new();
    private static readonly ManualResetEventSlim HasEnded = new();

    private readonly TaskCompletionSource _isMade = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private LinuxWebOptions _options = new("");
    private GCHandle _self;
    private IntPtr _window, _view, _context, _parent;
    private nuint _xid;

    static LinuxWebView()
    {
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (Pages.IsEmpty)
            {
                return;
            }

            var page = new nuint[1];
            OnGtkAsync(() => page[0] = FocusedPage()).Wait(TimeSpan.FromMilliseconds(300)); // now: once the window is there it has the keys itself
            Dispatcher.UIThread.Post(() => GiveKeysTo(window, page)); // the event comes before the window has its owner
        });
        Popup.IsOpenProperty.Changed.AddClassHandler<Popup>((popup, change) =>
        {
            OpenPopups.Remove(popup);
            if (change.NewValue is true)
            {
                OpenPopups.Add(popup);
            }
        });
    }

    // Menus, lists and flyouts that are open. Only on the thread of the window.
    private static readonly List<Popup> OpenPopups = [];

    /// <summary>A press in the page is one beside every menu that is open, but the window does not hear of it. Nor that its page has the keys now: a field somebody writes in would go on as if it had them.</summary>
    private void OnPressed()
    {
        if (TopLevel.GetTopLevel(this) is not { } window)
        {
            return;
        }

        foreach (var popup in OpenPopups.ToArray())
        {
            if (popup.FindLogicalAncestorOfType<Menu>() is { } menu)
            {
                menu.Close();
            }
            else if (popup.IsLightDismissEnabled)
            {
                popup.IsOpen = false;
            }
        }

        window.FocusManager?.ClearFocus();
    }

    /// <summary>What is missing on this computer ("libwebkit2gtk-4.1.so.0"), or null when the browser can start.</summary>
    public static string? Missing => Problem.Value;

    // All of them come on the thread of GTK.
    public event Action<string>? AddressChanged;
    public event Action<string>? TitleChanged;
    public event Action? Crashed;

    /// <summary>Alt with a letter, or F10 (null), pressed in the page: true when the window has taken it. Asked on the thread of the window.</summary>
    public Func<char?, bool>? KeyPressed { get; set; }

    /// <summary>Makes the browser in the control, which has to be in a window by now.</summary>
    public Task StartAsync(LinuxWebOptions options)
    {
        if (Missing is { } missing)
        {
            return Task.FromException(new DllNotFoundException(missing));
        }

        _options = options;
        return _isMade.Task.ContinueWith(_ => OnGtkAsync(MakeView), TaskScheduler.Default).Unwrap(); // no await in unsafe code
    }

    public void Navigate(Uri address) => Post(() => webkit_web_view_load_uri(_view, address.AbsoluteUri));

    public void Back() => Post(() => webkit_web_view_go_back(_view));

    public void Forward() => Post(() => webkit_web_view_go_forward(_view));

    public void Reload() => Post(() => webkit_web_view_reload(_view));

    public void Run(string script) => Post(() => webkit_web_view_run_javascript(_view, script, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero));

    /// <summary>"light", "dark" or "system" for what the page leaves to the browser.</summary>
    public void UseTheme(string theme) => Post(() => g_object_set(gtk_settings_get_default(), "gtk-application-prefer-dark-theme", theme == "dark" ? 1 : 0, IntPtr.Zero));

    /// <summary>The keys go to the page.</summary>
    public void TakeFocus() => Post(FocusView);

    /// <summary>The keys go back to the window around it.</summary>
    public void GiveFocus() => Post(() =>
    {
        _wants = 0;
        SetInputFocus((nuint)(nint)_parent);
    });

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        if (Missing is not null)
        {
            _isMade.TrySetResult();
            return base.CreateNativeControlCore(parent);
        }

        _parent = (TopLevel.GetTopLevel(this)?.TryGetPlatformHandle() ?? parent).Handle;
        _self = GCHandle.Alloc(this);
        OnGtkAsync(() =>
        {
            _window = gtk_window_new(0);
            gtk_window_set_default_size(_window, 800, 600);
            gtk_widget_realize(_window);
            _xid = gdk_x11_window_get_xid(gtk_widget_get_window(_window));
            Pages[_xid] = true;
        }).GetAwaiter().GetResult();
        _isMade.TrySetResult();
        return new PlatformHandle((nint)_xid, "XID");
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        if (_window == IntPtr.Zero)
        {
            base.DestroyNativeControlCore(control);
            return;
        }

        var (window, context, self) = (_window, _context, _self);
        Pages.TryRemove(_xid, out _);
        _window = _view = _context = IntPtr.Zero;
        Enqueue(() =>
        {
            gtk_widget_destroy(window);
            if (context != IntPtr.Zero)
            {
                g_object_unref(context);
            }

            self.Free();
        });
    }

    private void MakeView()
    {
        var data = webkit_website_data_manager_new("base-data-directory", System.IO.Path.Combine(_options.DataFolder, "data"), "base-cache-directory", System.IO.Path.Combine(_options.DataFolder, "cache"), IntPtr.Zero);
        if (_options.IgnoreCertificates)
        {
            webkit_website_data_manager_set_tls_errors_policy(data, 0);
        }

        if (_options.Proxy is { Length: > 0 } proxy)
        {
            var settings = webkit_network_proxy_settings_new(proxy, IntPtr.Zero);
            webkit_website_data_manager_set_network_proxy_settings(data, 2, settings);
            webkit_network_proxy_settings_free(settings);
        }

        _context = webkit_web_context_new_with_website_data_manager(data);
        g_object_unref(data);
        var cookies = webkit_web_context_get_cookie_manager(_context);
        System.IO.Directory.CreateDirectory(_options.DataFolder);
        webkit_cookie_manager_set_persistent_storage(cookies, System.IO.Path.Combine(_options.DataFolder, "cookies.sqlite"), 1);
        foreach (var cookie in _options.Cookies)
        {
            var made = soup_cookie_new(cookie.Name, cookie.Value, cookie.Domain, cookie.Path, -1);
            soup_cookie_set_secure(made, cookie.IsSecure ? 1 : 0);
            webkit_cookie_manager_add_cookie(cookies, made, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            soup_cookie_free(made);
        }

        var scripts = webkit_user_content_manager_new();
        if (_options.StartScript.Length > 0)
        {
            var script = webkit_user_script_new(_options.StartScript, 0, 0, IntPtr.Zero, IntPtr.Zero);
            webkit_user_content_manager_add_script(scripts, script);
            webkit_user_script_unref(script);
        }

        _view = g_object_new(webkit_web_view_get_type(), "web-context", _context, "user-content-manager", scripts, IntPtr.Zero);
        g_object_unref(scripts);
        webkit_settings_set_enable_developer_extras(webkit_web_view_get_settings(_view), _options.IsDeveloper ? 1 : 0);
        var self = GCHandle.ToIntPtr(_self);
        g_signal_connect_data(_view, "notify::uri", (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)&OnUri, self, IntPtr.Zero, 0);
        g_signal_connect_data(_view, "notify::title", (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)&OnTitle, self, IntPtr.Zero, 0);
        g_signal_connect_data(_view, "web-process-terminated", (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, int, IntPtr, void>)&OnTerminated, self, IntPtr.Zero, 0);
        g_signal_connect_data(_view, "decide-policy", (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, IntPtr, int>)&OnDecide, self, IntPtr.Zero, 0);
        g_signal_connect_data(_view, "authenticate", (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, int>)&OnAuthenticate, self, IntPtr.Zero, 0);
        g_signal_connect_data(_view, "load-failed-with-tls-errors", (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, int, IntPtr, int>)&OnCertificate, self, IntPtr.Zero, 0);
        g_signal_connect_data(_view, "button-press-event", (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, int>)&OnButton, self, IntPtr.Zero, 0);
        g_signal_connect_data(_view, "key-press-event", (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, int>)&OnKey, self, IntPtr.Zero, 0);
        gtk_container_add(_window, _view);

        // Shown before Avalonia has taken it, it would be a window of its own for the window manager, which hides it when it goes: the page stays black.
        for (var left = 300; left > 0 && !IsTaken(); left--)
        {
            Thread.Sleep(10);
        }

        gtk_widget_show_all(_window);
    }

    private bool IsTaken()
    {
        var display = gdk_x11_display_get_xdisplay(gdk_display_get_default());
        if (XQueryTree(display, _xid, out var root, out var parent, out var children, out _) == 0)
        {
            return true;
        }

        if (children != IntPtr.Zero)
        {
            XFree(children);
        }

        return parent != root;
    }

    /// <summary>The window of GTK is a child of Avalonia's: no window manager gives it the keys, a press in it does.</summary>
    private void FocusView()
    {
        _wants = _xid;
        SetInputFocus(_xid);
        gtk_widget_grab_focus(_view);
    }

    /// <summary>
    /// A dialog opened while the page has the keys: the window manager only knows the window around the page, whose last key is long ago, and may
    /// leave them where they are. And the page or its window may take them once more while the dialog appears. So for its first second they are the dialog's.
    /// </summary>
    private static void GiveKeysTo(Window window, nuint[] page)
    {
        if (window is not { Owner: Window owner, ShowActivated: true })
        {
            return;
        }

        var around = (nuint)(nint)(owner.TryGetPlatformHandle()?.Handle ?? 0);
        var left = 20;
        DispatcherTimer.Run(() =>
        {
            if (left-- == 0 || !window.IsVisible || window.TryGetPlatformHandle() is not { } handle)
            {
                return false;
            }

            Enqueue(() =>
            {
                var focused = Focused();
                if (focused == around || Pages.ContainsKey(focused))
                {
                    SetInputFocus((nuint)(nint)handle.Handle);
                    AskToActivate((nuint)(nint)handle.Handle);
                }
            });
            return true;
        }, TimeSpan.FromMilliseconds(50));

        // And back: the manager gives them to the window around the page, some time after the dialog has gone.
        window.Closed += (_, _) =>
        {
            Enqueue(() =>
            {
                if (page[0] != 0)
                {
                    _wants = page[0];
                }
            });
            var again = 40;
            DispatcherTimer.Run(() =>
            {
                if (owner.FocusManager?.GetFocusedElement() is TextBox)
                {
                    return false; // somebody writes in the window by now
                }

                Enqueue(() =>
                {
                    if (_wants != 0 && Pages.ContainsKey(_wants) && Focused() == around)
                    {
                        SetInputFocus(_wants);
                    }
                });
                return --again > 0;
            }, TimeSpan.FromMilliseconds(50));
        };
    }

    // The page that gets the keys back after a dialog, until the window wants them itself. Only on the thread of GTK.
    private static nuint _wants;

    private static nuint Focused()
    {
        XGetInputFocus(gdk_x11_display_get_xdisplay(gdk_display_get_default()), out var focused, out _);
        return focused;
    }

    private static nuint FocusedPage() => Focused() is var focused && Pages.ContainsKey(focused) ? focused : 0;

    private static void SetInputFocus(nuint window)
    {
        var display = gdk_display_get_default();
        gdk_x11_display_error_trap_push(display); // a window that is not shown takes no focus: that is no reason to end the app
        const int RevertToParent = 2;
        XSetInputFocus(gdk_x11_display_get_xdisplay(display), window, RevertToParent, 0);
        gdk_x11_display_error_trap_pop_ignored(display);
    }

    /// <summary>
    /// Avalonia goes by the window the manager calls the active one, so it is asked as a task bar asks (2): from a program (1) it would refuse a request
    /// whose last key is older than the one the page has had.
    /// </summary>
    private static void AskToActivate(nuint window)
    {
        const int ClientMessage = 33;
        const nint RedirectAndNotify = (1 << 20) | (1 << 19);
        var display = gdk_x11_display_get_xdisplay(gdk_display_get_default());
        var message = new ActivateMessage { Type = ClientMessage, Window = window, MessageType = XInternAtom(display, "_NET_ACTIVE_WINDOW", 0), Format = 32, Source = 2 };
        XSendEvent(display, XDefaultRootWindow(display), 0, RedirectAndNotify, ref message);
        XFlush(display);
    }

    /// <summary>An XClientMessageEvent, as large as an XEvent.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 192)]
    private struct ActivateMessage
    {
        [FieldOffset(0)] public int Type;
        [FieldOffset(32)] public nuint Window;
        [FieldOffset(40)] public nuint MessageType;
        [FieldOffset(48)] public int Format;
        [FieldOffset(56)] public nint Source;
    }

    // ---------------------------------------------------------------- the thread of GTK

    private void Post(Action action) => Enqueue(() =>
    {
        if (_view != IntPtr.Zero)
        {
            action();
        }
    });

    private static Task OnGtkAsync(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(() =>
        {
            try
            {
                action();
                done.SetResult();
            }
            catch (Exception exception)
            {
                done.SetException(exception);
            }
        });
        return done.Task;
    }

    private static void Enqueue(Action action)
    {
        Work.Enqueue(action);
        g_idle_add((IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, int>)&RunWork, IntPtr.Zero);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int RunWork(IntPtr data)
    {
        while (Work.TryDequeue(out var action))
        {
            action();
        }

        return 0;
    }

    private static string? StartGtk()
    {
        foreach (var library in new[] { Gtk, Gdk, WebKit, Soup, X11 })
        {
            if (!NativeLibrary.TryLoad(library, out _))
            {
                return library;
            }
        }

        var started = new TaskCompletionSource<bool>();
        new Thread(() =>
        {
            gdk_set_allowed_backends("x11");
            gtk_disable_setlocale();
            var isReady = gtk_init_check(IntPtr.Zero, IntPtr.Zero) != 0;
            started.SetResult(isReady);
            if (isReady)
            {
                gtk_main();
                HasEnded.Set();
                Thread.Sleep(Timeout.Infinite); // the thread stays: its own end would run code of GTK and WebKit once more, next to that of the process
            }
        }) { IsBackground = true, Name = "GTK" }.Start();
        if (!started.Task.GetAwaiter().GetResult())
        {
            return "X11";
        }

        AppDomain.CurrentDomain.ProcessExit += (_, _) => EndGtk();
        return null;
    }

    /// <summary>
    /// The program ends, and before it the loop of GTK, once it has done what waits in its queue. Nothing else stops it: it would go on painting the page while
    /// the end of the process takes the libraries apart. libX11 has given up its locks by then, and a few programs in a thousand crashed at that very last moment
    /// (exit code 134 or 139): with everything saved, but the desktop said that they stopped unexpectedly. One second at most: a page that hangs does not hold up
    /// the end.
    /// </summary>
    private static void EndGtk()
    {
        Enqueue(gtk_main_quit);
        HasEnded.Wait(TimeSpan.FromSeconds(1));
    }

    // ---------------------------------------------------------------- what the page tells

    private static LinuxWebView? Of(IntPtr data) => GCHandle.FromIntPtr(data).Target as LinuxWebView;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnUri(IntPtr view, IntPtr property, IntPtr data)
    {
        if (Marshal.PtrToStringUTF8(webkit_web_view_get_uri(view)) is { Length: > 0 } address)
        {
            Of(data)?.AddressChanged?.Invoke(address);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnTitle(IntPtr view, IntPtr property, IntPtr data)
    {
        if (Marshal.PtrToStringUTF8(webkit_web_view_get_title(view)) is { } title)
        {
            Of(data)?.TitleChanged?.Invoke(title);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnTerminated(IntPtr view, int reason, IntPtr data) => Of(data)?.Crashed?.Invoke();

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnDecide(IntPtr view, IntPtr decision, int type, IntPtr data)
    {
        const int Navigation = 0, NewWindow = 1;
        if (type is not (Navigation or NewWindow))
        {
            return 0;
        }

        var request = webkit_navigation_action_get_request(webkit_navigation_policy_decision_get_navigation_action(decision));
        if (!Uri.TryCreate(Marshal.PtrToStringUTF8(webkit_uri_request_get_uri(request)), UriKind.Absolute, out var address))
        {
            return 0;
        }

        if (Of(data)?._options.OpensOutside?.Invoke(address) == true)
        {
            webkit_policy_decision_ignore(decision);
            return 1;
        }

        if (type == NewWindow)
        {
            // one view, no tabs: it opens in here
            webkit_policy_decision_ignore(decision);
            webkit_web_view_load_uri(view, address.AbsoluteUri);
            return 1;
        }

        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnAuthenticate(IntPtr view, IntPtr request, IntPtr data)
    {
        if (webkit_authentication_request_is_retry(request) != 0 || Of(data)?._options.Credentials?.Invoke() is not { } login)
        {
            return 0; // WebKit asks the person
        }

        var credential = webkit_credential_new(login.UserName, login.Password, 0);
        webkit_authentication_request_authenticate(request, credential);
        webkit_credential_free(credential);
        return 1;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnCertificate(IntPtr view, IntPtr failed, IntPtr certificate, int errors, IntPtr data)
    {
        if (Of(data) is not { } self || !Uri.TryCreate(Marshal.PtrToStringUTF8(failed), UriKind.Absolute, out var address)
            || !Uri.TryCreate(self._options.CertificateOrigin, UriKind.Absolute, out var allowed) || address.GetLeftPart(UriPartial.Authority) != allowed.GetLeftPart(UriPartial.Authority))
        {
            return 0;
        }

        webkit_web_context_allow_tls_certificate_for_host(self._context, certificate, address.Host);
        webkit_web_view_load_uri(view, address.AbsoluteUri);
        return 1;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnButton(IntPtr view, IntPtr button, IntPtr data)
    {
        if (Of(data) is { } self)
        {
            self.FocusView();
            Dispatcher.UIThread.Post(self.OnPressed);
        }

        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnKey(IntPtr view, IntPtr pressed, IntPtr data)
    {
        const uint Alt = 8, Control = 4, F10 = 0xffc7;
        if (Of(data)?.KeyPressed is not { } handler || gdk_event_get_keyval(pressed, out var key) == 0 || gdk_event_get_state(pressed, out var state) == 0)
        {
            return 0;
        }

        if (key == F10 && (state & (Alt | Control)) == 0)
        {
            return Ask(handler, null) ? 1 : 0;
        }

        return key is > 32 and < 127 && (state & (Alt | Control)) == Alt && Ask(handler, char.ToUpperInvariant((char)key)) ? 1 : 0;
    }

    // Not for longer than a moment: the window may be waiting for this thread itself.
    private static bool Ask(Func<char?, bool> handler, char? letter)
    {
        var asked = Dispatcher.UIThread.InvokeAsync(() => handler(letter), DispatcherPriority.Send).GetTask();
        return asked.Wait(TimeSpan.FromMilliseconds(300)) && asked.Result;
    }

    // ---------------------------------------------------------------- the libraries

#pragma warning disable SYSLIB1054, CA2101, IDE1006 // the names of C; strings are UTF-8
    [DllImport(Gdk)] private static extern void gdk_set_allowed_backends([MarshalAs(UnmanagedType.LPUTF8Str)] string backends);
    [DllImport(Gdk)] private static extern nuint gdk_x11_window_get_xid(IntPtr window);
    [DllImport(Gdk)] private static extern IntPtr gdk_display_get_default();
    [DllImport(Gdk)] private static extern IntPtr gdk_x11_display_get_xdisplay(IntPtr display);
    [DllImport(Gdk)] private static extern void gdk_x11_display_error_trap_push(IntPtr display);
    [DllImport(Gdk)] private static extern void gdk_x11_display_error_trap_pop_ignored(IntPtr display);
    [DllImport(Gdk)] private static extern int gdk_event_get_keyval(IntPtr pressed, out uint key);
    [DllImport(Gdk)] private static extern int gdk_event_get_state(IntPtr pressed, out uint state);
    [DllImport(X11)] private static extern int XGetInputFocus(IntPtr display, out nuint window, out int revertTo);
    [DllImport(X11)] private static extern nuint XInternAtom(IntPtr display, [MarshalAs(UnmanagedType.LPStr)] string name, int onlyIfExists);
    [DllImport(X11)] private static extern nuint XDefaultRootWindow(IntPtr display);
    [DllImport(X11)] private static extern int XSendEvent(IntPtr display, nuint window, int propagate, nint mask, ref ActivateMessage message);
    [DllImport(X11)] private static extern int XFlush(IntPtr display);
    [DllImport(X11)] private static extern int XFree(IntPtr data);
    [DllImport(X11)] private static extern int XQueryTree(IntPtr display, nuint window, out nuint root, out nuint parent, out IntPtr children, out uint count);
    [DllImport(X11)] private static extern int XSetInputFocus(IntPtr display, nuint window, int revertTo, nuint time);
    [DllImport(Gtk)] private static extern void gtk_disable_setlocale();
    [DllImport(Gtk)] private static extern int gtk_init_check(IntPtr count, IntPtr arguments);
    [DllImport(Gtk)] private static extern void gtk_main();
    [DllImport(Gtk)] private static extern void gtk_main_quit();
    [DllImport(Gtk)] private static extern IntPtr gtk_window_new(int type);
    [DllImport(Gtk)] private static extern void gtk_window_set_default_size(IntPtr window, int width, int height);
    [DllImport(Gtk)] private static extern void gtk_widget_realize(IntPtr widget);
    [DllImport(Gtk)] private static extern IntPtr gtk_widget_get_window(IntPtr widget);
    [DllImport(Gtk)] private static extern void gtk_widget_show_all(IntPtr widget);
    [DllImport(Gtk)] private static extern void gtk_widget_grab_focus(IntPtr widget);
    [DllImport(Gtk)] private static extern void gtk_widget_destroy(IntPtr widget);
    [DllImport(Gtk)] private static extern void gtk_container_add(IntPtr container, IntPtr widget);
    [DllImport(Gtk)] private static extern IntPtr gtk_settings_get_default();
    [DllImport(GLib)] private static extern uint g_idle_add(IntPtr function, IntPtr data);
    [DllImport(GObject)] private static extern void g_object_unref(IntPtr instance);
    [DllImport(GObject)] private static extern IntPtr g_object_new(nuint type, [MarshalAs(UnmanagedType.LPUTF8Str)] string first, IntPtr firstValue, [MarshalAs(UnmanagedType.LPUTF8Str)] string second, IntPtr secondValue, IntPtr end);
    [DllImport(GObject)] private static extern void g_object_set(IntPtr instance, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int value, IntPtr end);
    [DllImport(GObject)] private static extern nuint g_signal_connect_data(IntPtr instance, [MarshalAs(UnmanagedType.LPUTF8Str)] string signal, IntPtr handler, IntPtr data, IntPtr destroy, int flags);
    [DllImport(WebKit)] private static extern IntPtr webkit_website_data_manager_new([MarshalAs(UnmanagedType.LPUTF8Str)] string first, [MarshalAs(UnmanagedType.LPUTF8Str)] string firstValue, [MarshalAs(UnmanagedType.LPUTF8Str)] string second, [MarshalAs(UnmanagedType.LPUTF8Str)] string secondValue, IntPtr end);
    [DllImport(WebKit)] private static extern void webkit_website_data_manager_set_tls_errors_policy(IntPtr manager, int policy);
    [DllImport(WebKit)] private static extern void webkit_website_data_manager_set_network_proxy_settings(IntPtr manager, int mode, IntPtr settings);
    [DllImport(WebKit)] private static extern IntPtr webkit_network_proxy_settings_new([MarshalAs(UnmanagedType.LPUTF8Str)] string proxy, IntPtr ignored);
    [DllImport(WebKit)] private static extern void webkit_network_proxy_settings_free(IntPtr settings);
    [DllImport(WebKit)] private static extern IntPtr webkit_web_context_new_with_website_data_manager(IntPtr manager);
    [DllImport(WebKit)] private static extern IntPtr webkit_web_context_get_cookie_manager(IntPtr context);
    [DllImport(WebKit)] private static extern void webkit_web_context_allow_tls_certificate_for_host(IntPtr context, IntPtr certificate, [MarshalAs(UnmanagedType.LPUTF8Str)] string host);
    [DllImport(WebKit)] private static extern void webkit_cookie_manager_set_persistent_storage(IntPtr manager, [MarshalAs(UnmanagedType.LPUTF8Str)] string file, int storage);
    [DllImport(WebKit)] private static extern void webkit_cookie_manager_add_cookie(IntPtr manager, IntPtr cookie, IntPtr cancellable, IntPtr callback, IntPtr data);
    [DllImport(WebKit)] private static extern IntPtr webkit_user_content_manager_new();
    [DllImport(WebKit)] private static extern void webkit_user_content_manager_add_script(IntPtr manager, IntPtr script);
    [DllImport(WebKit)] private static extern IntPtr webkit_user_script_new([MarshalAs(UnmanagedType.LPUTF8Str)] string source, int frames, int time, IntPtr allowed, IntPtr blocked);
    [DllImport(WebKit)] private static extern void webkit_user_script_unref(IntPtr script);
    [DllImport(WebKit)] private static extern nuint webkit_web_view_get_type();
    [DllImport(WebKit)] private static extern IntPtr webkit_web_view_get_settings(IntPtr view);
    [DllImport(WebKit)] private static extern void webkit_settings_set_enable_developer_extras(IntPtr settings, int isEnabled);
    [DllImport(WebKit)] private static extern void webkit_web_view_load_uri(IntPtr view, [MarshalAs(UnmanagedType.LPUTF8Str)] string address);
    [DllImport(WebKit)] private static extern void webkit_web_view_go_back(IntPtr view);
    [DllImport(WebKit)] private static extern void webkit_web_view_go_forward(IntPtr view);
    [DllImport(WebKit)] private static extern void webkit_web_view_reload(IntPtr view);
    [DllImport(WebKit)] private static extern IntPtr webkit_web_view_get_uri(IntPtr view);
    [DllImport(WebKit)] private static extern IntPtr webkit_web_view_get_title(IntPtr view);
    [DllImport(WebKit)] private static extern void webkit_web_view_run_javascript(IntPtr view, [MarshalAs(UnmanagedType.LPUTF8Str)] string script, IntPtr cancellable, IntPtr callback, IntPtr data);
    [DllImport(WebKit)] private static extern IntPtr webkit_navigation_policy_decision_get_navigation_action(IntPtr decision);
    [DllImport(WebKit)] private static extern IntPtr webkit_navigation_action_get_request(IntPtr action);
    [DllImport(WebKit)] private static extern IntPtr webkit_uri_request_get_uri(IntPtr request);
    [DllImport(WebKit)] private static extern void webkit_policy_decision_ignore(IntPtr decision);
    [DllImport(WebKit)] private static extern int webkit_authentication_request_is_retry(IntPtr request);
    [DllImport(WebKit)] private static extern void webkit_authentication_request_authenticate(IntPtr request, IntPtr credential);
    [DllImport(WebKit)] private static extern IntPtr webkit_credential_new([MarshalAs(UnmanagedType.LPUTF8Str)] string user, [MarshalAs(UnmanagedType.LPUTF8Str)] string password, int persistence);
    [DllImport(WebKit)] private static extern void webkit_credential_free(IntPtr credential);
    [DllImport(Soup)] private static extern IntPtr soup_cookie_new([MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, [MarshalAs(UnmanagedType.LPUTF8Str)] string domain, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int age);
    [DllImport(Soup)] private static extern void soup_cookie_set_secure(IntPtr cookie, int isSecure);
    [DllImport(Soup)] private static extern void soup_cookie_free(IntPtr cookie);
#pragma warning restore SYSLIB1054, CA2101, IDE1006
}
