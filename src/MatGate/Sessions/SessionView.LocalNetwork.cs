using Avalonia.Controls;
using Avalonia.Layout;
using MatGate.Controls;
using MatGate.Core.Business;
using MatGate.Core.Infrastructure;

namespace MatGate.Sessions;

/// <summary>
/// macOS' "Lokales Netzwerk": before a direct connection into the local network, MatGate checks whether macOS lets it in
/// (<see cref="LocalNetworkAccess"/>). If not, the session says so instead of "nicht erreichbar", offers the system settings and waits -
/// the check itself makes macOS ask, and once the user allows it the session connects by itself.
/// </summary>
public sealed partial class SessionView
{
    /// <summary>How long a session waits for the permission before it gives up (the user may still be reading the question).</summary>
    internal static TimeSpan LocalNetworkWait { get; set; } = TimeSpan.FromMinutes(3);

    internal static TimeSpan LocalNetworkPoll { get; set; } = TimeSpan.FromSeconds(1.5);

    /// <summary>The settings page of the permission (Privacy &amp; Security › Local Network).</summary>
    internal const string LocalNetworkSettingsUrl = "x-apple.systempreferences:com.apple.preference.security?Privacy_LocalNetwork";

    internal static string LocalNetworkText => T("MatGate braucht Zugriff auf das lokale Netzwerk.", "MatGate needs access to the local network.");

    private readonly Button _localNetworkSettings = CreateLocalNetworkButton();

    internal Button LocalNetworkSettingsButton => _localNetworkSettings;

    private static Button CreateLocalNetworkButton()
    {
        var button = Ui.Button("settings", T("Systemeinstellungen öffnen", "Open System Settings"));
        button.IsVisible = false;
        button.HorizontalAlignment = HorizontalAlignment.Center;
        button.Click += (_, _) => Ui.OpenExternal(LocalNetworkSettingsUrl);
        return button;
    }

    /// <summary>
    /// True when the session may go on: the rule does not apply, macOS lets MatGate in, or the user allowed it while the session waited.
    /// False when the session ended here (given up, or cancelled).
    /// </summary>
    private async Task<bool> WaitForLocalNetworkAsync(CancellationToken token)
    {
        try
        {
            if (LocalNetworkAccess.DirectHost(_connection) is not { } host || !await LocalNetworkAccess.IsBlockedAsync(host, token))
            {
                return true;
            }

            Log.Info($"Session {_connection.Id}: macOS keeps MatGate out of the local network ({host}); waiting for the permission.");
            Ui.Post(() =>
            {
                _localNetworkSettings.IsVisible = true;
                ShowState(T("Warte auf Zugriff", "Waiting for access"), "clock", Tone.Warning, LocalNetworkText);
            });

            var until = DateTime.UtcNow + LocalNetworkWait;
            while (DateTime.UtcNow < until)
            {
                await Task.Delay(LocalNetworkPoll, token);
                if (!await LocalNetworkAccess.IsBlockedAsync(host, token))
                {
                    Log.Info($"Session {_connection.Id}: the local network is allowed now.");
                    Ui.Post(() =>
                    {
                        _localNetworkSettings.IsVisible = false;
                        ShowState(T("Verbinde …", "Connecting…"), "refresh", Tone.Accent, F("Verbinde mit {0} …", "Connecting to {0}…", Protocols.Address(_connection)));
                    });
                    return true;
                }
            }

            Ui.Post(() => Ended(LocalNetworkText));
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
