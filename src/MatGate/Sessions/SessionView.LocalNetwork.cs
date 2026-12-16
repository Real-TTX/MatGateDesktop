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

    private readonly Button _localNetworkSettings = CreateLocalNetworkButton();

    internal Button LocalNetworkSettingsButton => _localNetworkSettings;

    private static Button CreateLocalNetworkButton()
    {
        var button = Ui.Button("settings", "Systemeinstellungen öffnen");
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
                ShowState("Warte auf macOS", "clock", Tone.Warning,
                    $"{Protocols.Address(_connection)} liegt im lokalen Netzwerk, und macOS lässt MatGate dort noch nicht hinein.\n\n"
                    + "Fragt macOS, ob MatGate Geräte im lokalen Netzwerk finden darf: „Erlauben“ – MatGate verbindet sich dann von selbst. "
                    + "Sonst in den Systemeinstellungen unter Datenschutz & Sicherheit › Lokales Netzwerk MatGate einschalten.");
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
                        ShowState("Verbinde …", "refresh", Tone.Accent, $"Verbinde mit {Protocols.Address(_connection)} …");
                    });
                    return true;
                }
            }

            Ui.Post(() => Ended(
                $"{Protocols.Address(_connection)} liegt im lokalen Netzwerk, und macOS lässt MatGate nicht hinein.\n\n"
                + "Systemeinstellungen › Datenschutz & Sicherheit › Lokales Netzwerk: MatGate einschalten, dann „Neu verbinden“. "
                + "Ist MatGate dort schon an, einmal aus- und wieder einschalten – nach einem Update erkennt macOS die App sonst nicht wieder."));
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
