using Avalonia.Controls;
using MatGate.Core.Business;
using MatGate.Core.Models;

namespace MatGate.Sessions;

/// <summary>The browser of a website tab on Linux: WebKitGTK, with the proxy, the certificates and the sign-ins of the connection.</summary>
internal sealed class LinuxBrowser : IBrowser
{
    private readonly LinuxWebView _view = new();

    public LinuxBrowser()
    {
        _view.AddressChanged += address => AddressChanged?.Invoke(address);
        _view.TitleChanged += title => TitleChanged?.Invoke(title);
    }

    public event Action<string>? AddressChanged;

    public event Action<string>? TitleChanged;

    public Control Control => _view;

    public async Task StartAsync(BrowserOptions options)
    {
        if (LinuxWebView.Missing is not null)
        {
            throw new BusinessException(T("Für Websites im Tab fehlt WebKitGTK 4.1 (Debian und Ubuntu: libwebkit2gtk-4.1-0). „Im Browser öffnen“ geht auch ohne.", "WebKitGTK 4.1 is missing for websites in a tab (Debian and Ubuntu: libwebkit2gtk-4.1-0). “Open in browser” works without it."));
        }

        await _view.StartAsync(new LinuxWebOptions(options.DataFolder)
        {
            Proxy = options.Proxy,
            IgnoreCertificates = options.IgnoreCertificate,
            Credentials = options.BasicCredentials,
            Cookies = [.. options.Cookies.Select(cookie => new LinuxWebCookie(cookie.Name, cookie.Value, cookie.Domain, cookie.Path, IsSecure: true))],
        });
        _view.Navigate(options.Start);
    }

    public void Navigate(Uri address) => _view.Navigate(address);

    public void Back() => _view.Back();

    public void Forward() => _view.Forward();

    public void Reload() => _view.Reload();

    public void Close()
    {
        // the view goes with its control
    }
}
