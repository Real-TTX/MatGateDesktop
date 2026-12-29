namespace MatGate.Sessions;

/// <summary>
/// The engine (Mat.Remote) says what went wrong in English; the session shows the common ones in German. A message it does not know
/// stays as it is (with its details, which help more than a vague German sentence).
/// </summary>
internal static class SessionMessages
{
    private static readonly (string Engine, string German, string English)[] Known =
    [
        ("The RDP server could not be reached.", "Der Remote-Desktop ist nicht erreichbar.", "The remote desktop cannot be reached."),
        ("The RDP server did not answer in time.", "Der Remote-Desktop hat nicht rechtzeitig geantwortet.", "The remote desktop did not answer in time."),
        ("The RDP server refused the connection.", "Der Remote-Desktop hat die Verbindung abgelehnt.", "The remote desktop refused the connection."),
        ("The host name could not be resolved.", "Den Rechnernamen gibt es nicht (DNS).", "This computer name does not exist (DNS)."),
        ("The server did not answer like an RDP server.", "Unter dieser Adresse antwortet kein Remote-Desktop.", "No remote desktop answers at this address."),
        ("The RDP server wants a user name and password before it shows anything.", "Der Remote-Desktop will zuerst Benutzer und Passwort.", "The remote desktop wants a user name and password first."),
        ("This user is not allowed to sign in over Remote Desktop on this server.", "Dieser Benutzer darf sich auf diesem Server nicht per Remote Desktop anmelden.", "This user may not sign in to this server over Remote Desktop."),
        ("The connection was cancelled.", "Die Verbindung wurde abgebrochen.", "The connection was canceled."),
        ("The login was cancelled.", "Die Anmeldung wurde abgebrochen.", "The sign-in was canceled."),
        ("The password was refused.", "Das Passwort wurde abgelehnt.", "The password was refused."),
        ("The connection to the VNC server was lost.", "Die Verbindung zum VNC-Server ist abgerissen.", "The connection to the VNC server was lost."),
        ("The RDP server showed no certificate.", "Der Remote-Desktop hat kein Zertifikat gezeigt.", "The remote desktop showed no certificate."),
        ("The RDP server has no certificate for a secure connection.", "Der Remote-Desktop hat kein Zertifikat für eine sichere Verbindung.", "The remote desktop has no certificate for a secure connection."),
        // terminal servers: licences (what stands behind the text, "(code 8).", stays)
        ("The RDP server found no licence server for Remote Desktop, and its grace period is over.", "Der Terminalserver findet keinen Lizenzserver, und seine Karenzzeit ist abgelaufen.", "The terminal server finds no license server, and its grace period is over."),
        ("The RDP server did not accept MatGate's part of the licence exchange", "Der Terminalserver hat den Lizenzaustausch mit MatGate nicht angenommen", "The terminal server did not accept the license exchange with MatGate"),
        ("The RDP server refused the connection for licensing reasons", "Der Terminalserver hat die Verbindung aus Lizenzgründen abgelehnt", "The terminal server refused the connection for licensing reasons"),
        ("The RDP server sent no certificate for the licence exchange.", "Der Terminalserver hat für den Lizenzaustausch kein Zertifikat geschickt.", "The terminal server sent no certificate for the license exchange."),
        ("The server found no licence server for Remote Desktop.", "Der Terminalserver findet keinen Lizenzserver.", "The terminal server finds no license server."),
        ("The server has no free Remote Desktop licence for this connection.", "Der Terminalserver hat keine freie Remote-Desktop-Lizenz.", "The terminal server has no free Remote Desktop license."),
        ("The server does not accept the Remote Desktop licence this computer showed.", "Der Terminalserver nimmt die Remote-Desktop-Lizenz dieses Computers nicht an.", "The terminal server does not accept this computer's Remote Desktop license."),
        ("The server could not renew this computer's Remote Desktop licence.", "Der Terminalserver konnte die Remote-Desktop-Lizenz dieses Computers nicht erneuern.", "The terminal server could not renew this computer's Remote Desktop license."),
        ("The server is not licensed for Remote Desktop connections.", "Der Server hat keine Lizenz für Remote-Desktop-Verbindungen.", "The server is not licensed for Remote Desktop connections."),
        ("The server ended the connection for licensing reasons", "Der Terminalserver hat die Verbindung aus Lizenzgründen beendet", "The terminal server ended the connection for licensing reasons"),
        // the screen of an agent
        ("macOS does not let the agent see the screen: allow it under System Settings > Privacy & Security > Screen Recording.",
            "Schalte „matgate-agent“ am Mac unter Systemeinstellungen › Datenschutz & Sicherheit › Bildschirm- & Systemaudioaufnahme ein.",
            "Switch on “matgate-agent” on the Mac under System Settings › Privacy & Security › Screen & System Audio Recording."),
        ("Nobody is signed in at this Mac, and its sign-in window cannot be shown yet - it can after the Mac's next restart or sign-out.",
            "Am Mac ist niemand angemeldet. Sein Anmeldefenster ist nach dem nächsten Neustart zu sehen.", "Nobody is signed in at the Mac. Its sign-in window can be seen after the next restart."),
        ("Nobody is signed in at this Mac, and the screen at its sign-in window ended right away.",
            "Am Mac ist niemand angemeldet, und sein Anmeldefenster ist gerade nicht zu sehen.", "Nobody is signed in at the Mac, and its sign-in window cannot be seen right now."),
        ("Nobody is signed in at this Mac, and its sign-in window did not start the screen",
            "Am Mac ist niemand angemeldet, und sein Anmeldefenster ist gerade nicht zu sehen", "Nobody is signed in at the Mac, and its sign-in window cannot be seen right now"),
        ("This machine shows no screen right now.", "Der Computer zeigt gerade keinen Bildschirm.", "The computer shows no screen right now."),
        ("The machine shows no screen right now.", "Der Computer zeigt gerade keinen Bildschirm.", "The computer shows no screen right now."),
        ("The screen could not be captured.", "Der Bildschirm ließ sich nicht aufnehmen.", "The screen could not be captured."),
        // farms with a connection broker
        ("The connection broker of the server farm could not place this session.", "Der Verbindungsbroker der Serverfarm konnte die Sitzung nicht zuteilen.", "The connection broker of the server farm could not place this session."),
        ("The servers of the farm keep passing the session on to one another.", "Die Server der Farm reichen die Sitzung immer weiter.", "The servers of the farm keep passing the session on."),
        ("The RDP server passes the session on to another one, but does not say where.", "Der Remote-Desktop gibt die Sitzung an einen anderen Server weiter, sagt aber nicht an welchen.", "The remote desktop passes the session on to another server, but does not say which one."),
        ("The connection broker's routing token is too long for a connection request.", "Der Verbindungsbroker verlangt ein zu langes Routing-Token.", "The connection broker asks for a routing token that is too long."),
    ];

    // Through a tunnel ("über MatGate") the farm's other servers cannot be reached; the engine names the one the session is on.
    private const string OtherServer = "The session is on another server of the farm (";

    public static string German(string message)
    {
        if (message.StartsWith(OtherServer, StringComparison.Ordinal) && message.IndexOf(')', OtherServer.Length) is var end and > 0)
        {
            return F("Die Sitzung liegt auf einem anderen Server der Farm: {0}. Lege eine Verbindung zu diesem Server an.", "The session is on another server of the farm: {0}. Create a connection to that server.", message[OtherServer.Length..end]);
        }

        foreach (var (engine, german, english) in Known)
        {
            if (message.StartsWith(engine, StringComparison.Ordinal))
            {
                return T(german, english) + message[engine.Length..];
            }
        }

        return message;
    }
}
