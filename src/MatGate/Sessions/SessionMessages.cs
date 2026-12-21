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
    ];

    public static string German(string message)
    {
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
