using Avalonia.Controls;
using MatDesktop;
using MatGate.Core.Business;
using MatGate.Core.Models;
using MatGate.Dialogs;

namespace MatGate.Controls;

/// <summary>
/// "Agent installieren" beside the connections of a MatGate server: makes this computer reachable through that server (<see cref="AgentSetup"/>). Once it is installed the same
/// button takes it off again ("Agent entfernen"). Not there at all where the server knows no agents or the person may not create connections.
/// </summary>
public sealed class AgentSetupButton : Button
{
    public const string Icon = "monitor";

    private Guid _accountId;
    private bool _working;

    public AgentSetupButton()
    {
        this.Themed("MatButton");
        Load(Guid.Empty);
        Click += async (_, _) => await RunAsync();
    }

    /// <summary>What there is to say goes to the page the button is on.</summary>
    public Action<string, InfoSeverity>? Told { get; set; }

    protected override Type StyleKeyOverride => typeof(Button);

    /// <summary>The server the button is for.</summary>
    public void Load(Guid accountId)
    {
        _accountId = accountId;
        var isInstalled = AgentSetup.IsInstalledFor(accountId);
        IsVisible = isInstalled || AgentSetup.IsOffered(accountId);
        IsEnabled = !_working;
        var text = isInstalled ? T("Agent entfernen", "Remove agent") : T("Agent installieren", "Install agent");
        if (Content is not IconLabel shown || shown.Text != text)
        {
            Content = new IconLabel { Icon = Icon, Text = text };
            ToolTip.SetTip(this, isInstalled
                ? T("Dieser Computer ist dann nicht mehr über den Server erreichbar", "This computer can then no longer be reached through the server")
                : T("Macht diesen Computer über den Server erreichbar", "Makes this computer reachable through the server"));
        }
    }

    /// <summary>Asks, then installs the agent on this computer or takes it off again.</summary>
    public async Task RunAsync()
    {
        var accountId = _accountId;
        if (_working || MatgateService.Find(accountId) is not { } account)
        {
            return;
        }

        var remove = AgentSetup.IsInstalledFor(accountId);
        var name = AgentSetup.ComputerName;
        var agreed = remove
            ? await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Agent entfernen?", "Remove the agent?"),
                F("„{0}“ ist dann nicht mehr über „{1}“ erreichbar.", "“{0}” can then no longer be reached through “{1}”.", name, account.Name), T("Entfernen", "Remove"), isDestructive: true)
            : await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Agent auf diesem Computer installieren?", "Install the agent on this computer?"),
                F("Über „{1}“ erreichst du dann Bildschirm, Dateien und Terminal von „{0}“.", "Through “{1}” you then reach the screen, files and terminal of “{0}”.", name, account.Name), T("Installieren", "Install"));
        if (!agreed)
        {
            return;
        }

        _working = true;
        IsEnabled = false;
        Told?.Invoke(remove ? T("Der Agent wird entfernt …", "The agent is being removed …") : T("Der Agent wird installiert …", "The agent is being installed …"), InfoSeverity.Info);
        try
        {
            if (remove)
            {
                await AgentSetup.RemoveAsync(accountId);
                Told?.Invoke(T("Der Agent ist entfernt.", "The agent is removed."), InfoSeverity.Success);
            }
            else if (await AgentSetup.InstallAsync(accountId))
            {
                // On a Mac the agent asks for the screen's two permissions by itself, right after it starts.
                var reachable = F("„{0}“ ist jetzt über „{1}“ erreichbar.", "“{0}” can now be reached through “{1}”.", name, account.Name);
                Told?.Invoke(OperatingSystem.IsMacOS() ? reachable + " " + T("macOS fragt noch nach zwei Freigaben: erlauben.", "macOS asks for two permissions: allow them.") : reachable, InfoSeverity.Success);
            }
            else
            {
                Told?.Invoke(T("Der Agent ist installiert, aber noch nicht mit dem Server verbunden.", "The agent is installed, but not connected to the server yet."), InfoSeverity.Warning);
            }
        }
        catch (BusinessException exception)
        {
            Told?.Invoke(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            _working = false;
            Load(_accountId);
        }
    }
}
