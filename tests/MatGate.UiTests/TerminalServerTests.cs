using MatGate.Core.Infrastructure;
using MatGate.Sessions;
using Matgate.Display.Rdp;

namespace MatGate.UiTests;

/// <summary>
/// Terminal servers with licences and farms with a broker: what MatGate adds to the engine - the words of its messages and the folder for the
/// licences. The exchange itself is tested where it lives (external/Matgate/tests/unit/Rdp.Tests).
/// </summary>
public sealed class TerminalServerTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose()
    {
        App.ApplyLanguage("de");
        _data.Dispose();
    }

    [Theory]
    [InlineData("The RDP server refused the connection for licensing reasons (code 9).", "Der Terminalserver hat die Verbindung aus Lizenzgründen abgelehnt (code 9).", "The terminal server refused the connection for licensing reasons (code 9).")]
    [InlineData("The server has no free Remote Desktop licence for this connection.", "Der Terminalserver hat keine freie Remote-Desktop-Lizenz.", "The terminal server has no free Remote Desktop license.")]
    [InlineData("The RDP server refused the connection.", "Der Remote-Desktop hat die Verbindung abgelehnt.", "The remote desktop refused the connection.")]
    [InlineData("macOS does not let the agent see the screen: allow it under System Settings > Privacy & Security > Screen Recording.",
        "Schalte „matgate-agent“ am Mac unter Systemeinstellungen › Datenschutz & Sicherheit › Bildschirm- & Systemaudioaufnahme ein.",
        "Switch on “matgate-agent” on the Mac under System Settings › Privacy & Security › Screen & System Audio Recording.")]
    [InlineData("The session is on another server of the farm (ts2.example), which this connection's tunnel does not reach. Make a connection to that server.",
        "Die Sitzung liegt auf einem anderen Server der Farm: ts2.example. Lege eine Verbindung zu diesem Server an.",
        "The session is on another server of the farm: ts2.example. Create a connection to that server.")]
    public void The_engines_messages_are_shown_in_the_language_of_the_program(string engine, string german, string english)
    {
        App.ApplyLanguage("de");
        Assert.Equal(german, SessionMessages.German(engine));
        App.ApplyLanguage("en");
        Assert.Equal(english, SessionMessages.German(engine));
    }

    [Fact]
    public void Licences_live_in_the_data_folder_of_this_computer()
    {
        Assert.StartsWith(AppPaths.DataDirectory, AppPaths.RemoteDesktopLicenceDirectory);
        // Nothing is written until a terminal server asks for a licence.
        _ = new RdpLicenseStore(AppPaths.RemoteDesktopLicenceDirectory);
        Assert.False(Directory.Exists(AppPaths.RemoteDesktopLicenceDirectory));
    }
}
