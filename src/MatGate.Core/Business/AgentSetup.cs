using System.Security.Cryptography;
using Matgate.Agent.Install;
using MatGate.Core.Infrastructure;
using MatGate.Core.Models;

namespace MatGate.Core.Business;

/// <summary>
/// "Agent installieren": makes this computer reachable through a Matgate - its screen, the files of the person's folder and a terminal - with one button. The connection in Matgate and
/// the agent here belong together by a password nobody sees: it is made here, goes to Matgate with the new connection and to the agent in a file that the agent deletes, and is forgotten.
/// The agent (Matgate's own program from <c>agent-latest</c>, checked: <see cref="AgentPackage"/>) becomes a service of the system, which takes administrator rights
/// (<see cref="ElevatedAgent"/>: Windows and macOS ask themselves); it connects itself to Matgate, nothing on this computer listens for others. When it does not work out, the new
/// connection goes again. An agent that is there already is never touched. Who may create connections in Matgate may do this; what the agent may do for whom stays Matgate's.
/// </summary>
public static class AgentSetup
{
    private static readonly SemaphoreSlim Working = new(1, 1);

    /// <summary>How long the new agent has to come to Matgate until the page says that it did not yet (tests: shorter).</summary>
    internal static TimeSpan OnlineWait { get; set; } = TimeSpan.FromSeconds(40);

    internal static TimeSpan OnlinePoll { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>How long a removed agent has to be gone from the disk: on Windows it deletes itself some seconds after it ended.</summary>
    internal static TimeSpan GoneWait { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>The program for this system, null where there is none for an app to install (Linux: the agent's own setup).</summary>
    internal static Func<string?> PlatformOf { get; set; } = () => AgentPackage.Platform;

    /// <summary>The name of this computer, as its agent is called.</summary>
    public static string ComputerName => Environment.MachineName.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ? Environment.MachineName[..^6] : Environment.MachineName;

    /// <summary>The button "Agent installieren" is there: a Matgate that knows agents, a user who may create connections, a system with an agent.</summary>
    public static bool IsOffered(Guid accountId) =>
        PlatformOf() is not null && !IsInstalledFor(accountId) && MatgateService.CanCreate(accountId) && MatgateService.Find(accountId)?.HasAgents == true;

    /// <summary>The agent of this computer was installed here, for this account: "Agent entfernen".</summary>
    public static bool IsInstalledFor(Guid accountId) => SettingsService.Get().Agent?.AccountId == accountId && ElevatedAgent.IsInstalled && !AccessPolicy.IsConfigurationLocked;

    /// <summary>Installs the agent and creates its connection in Matgate. True: it is connected; false: installed, but not there yet.</summary>
    public static async Task<bool> InstallAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureMatgateAllowed();
        AccessPolicy.EnsureConfigurationEditable();
        var account = MatgateService.Find(accountId) ?? throw new BusinessException(T("Diesen MatGate-Server gibt es hier nicht mehr.", "This MatGate server is no longer here."));
        if (!account.HasAgents)
        {
            throw new BusinessException(F("„{0}“ kennt keine Agenten: Der Server braucht MatGate 0.107.", "“{0}” knows no agents: the server needs MatGate 0.107.", account.Name));
        }

        if (ElevatedAgent.IsInstalled)
        {
            throw new BusinessException(T("Auf diesem Computer ist schon ein MatGate Agent installiert.", "A MatGate agent is already installed on this computer."));
        }

        if (!await Working.WaitAsync(0, cancellationToken))
        {
            throw new BusinessException(T("Der Agent wird gerade eingerichtet.", "The agent is being set up."));
        }

        try
        {
            ElevatedAgent.DeleteLeftoverSecretFiles(AppPaths.SecretFileDirectory, Log.Info);
            using var program = await SaidHere(() => AgentPackage.EnsureAsync(AppPaths.DataDirectory, AgentPackage.MinimumVersion, CloudClient.UserAgent, Log.Info, cancellationToken));
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            var (connection, isNew) = await ConnectionForAsync(account, token, cancellationToken);
            int exitCode;
            try
            {
                exitCode = await SetUpAsync(program, account, connection.Name, token, cancellationToken);
            }
            catch
            {
                await TakeBackAsync(accountId, connection, isNew);
                throw;
            }

            if (exitCode is not (ElevatedAgent.SetupOk or ElevatedAgent.SetupNotAnswering))
            {
                Log.Warning($"Agent setup: exit code {exitCode}.");
                await TakeBackAsync(accountId, connection, isNew);
                throw new BusinessException(F("Der Agent wurde nicht installiert (Fehler {0}).", "The agent was not installed (error {0}).", exitCode));
            }

            SettingsService.UpdateAgent(new InstalledAgent { AccountId = accountId, ConnectionId = connection.Id });
            Log.Info($"Agent {program.Version} installed for Matgate {accountId}, connection {connection.Id}.");
            return await IsOnlineAsync(accountId, connection.Id, cancellationToken);
        }
        finally
        {
            Working.Release();
        }
    }

    /// <summary>Takes the agent this app installed off the computer again, and its connection off Matgate.</summary>
    public static async Task RemoveAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureMatgateAllowed();
        AccessPolicy.EnsureConfigurationEditable();
        if (SettingsService.Get().Agent is not { } installed || installed.AccountId != accountId)
        {
            throw new BusinessException(T("Diesen Agenten hat MatGate hier nicht installiert.", "MatGate did not install this agent here."));
        }

        if (!await Working.WaitAsync(0, cancellationToken))
        {
            throw new BusinessException(T("Der Agent wird gerade eingerichtet.", "The agent is being set up."));
        }

        try
        {
            if (ElevatedAgent.IsInstalled)
            {
                // The question for administrator rights waits for an answer: never on the thread of the window.
                var program = ElevatedAgent.InstalledProgramPath;
                var exitCode = await SaidHere(() => Task.Run(() => ElevatedAgent.RunAsync(program, ["uninstall"], cancellationToken, OperatingSystem.IsMacOS() ? ChecksumOf(program) : null, Log.Info), cancellationToken));
                if (exitCode != 0)
                {
                    throw new BusinessException(F("Der Agent wurde nicht entfernt (Fehler {0}).", "The agent was not removed (error {0}).", exitCode));
                }

                // Until then it would count as an agent that is there: nobody could install a new one.
                for (var waiting = System.Diagnostics.Stopwatch.StartNew(); ElevatedAgent.IsInstalled && waiting.Elapsed < GoneWait;)
                {
                    await Task.Delay(OnlinePoll, cancellationToken);
                }
            }

            SettingsService.UpdateAgent(null);
            Log.Info($"Agent of Matgate {accountId} removed.");
            if (MatgateService.FindConnection(accountId, installed.ConnectionId) is { } connection)
            {
                await MatgateService.DeleteConnectionAsync(accountId, connection.Id, cancellationToken);
            }
        }
        finally
        {
            Working.Release();
        }
    }

    // A new connection of the person's own (one for others only where Matgate gives nothing else). The one of an agent that was here before and is gone (removed in Windows) gets the new
    // password instead: its place, its name and who may use it stay.
    private static async Task<(MatgateConnectionItem Connection, bool IsNew)> ConnectionForAsync(MatgateAccount account, string token, CancellationToken cancellationToken)
    {
        if (SettingsService.Get().Agent is { } before && before.AccountId == account.Id && MatgateService.FindConnection(account.Id, before.ConnectionId) is { } known
            && known.ProtocolKind?.IsAgent() == true && MatgateService.CanEdit(known))
        {
            return (await MatgateService.SaveConnectionAsync(account.Id, known.Id, MatgateConnectionDraft.Of(known) with { Password = token }, known, cancellationToken), false);
        }

        var draft = new MatgateConnectionDraft
        {
            Name = ComputerName,
            Protocol = ConnectionProtocol.Agent,
            Password = token,
            Shared = MatgateService.Library(account.Id)?.User.CanCreatePrivate != true,
        };
        return (await MatgateService.SaveConnectionAsync(account.Id, null, draft, null, cancellationToken), true);
    }

    private static async Task<int> SetUpAsync(AgentProgram program, MatgateAccount account, string name, string token, CancellationToken cancellationToken)
    {
        var tokenFile = ElevatedAgent.WriteSecretFile(AppPaths.SecretFileDirectory, token);
        try
        {
            // The folder is named here: the setup runs as the administrator who answered the question, which may be somebody else.
            var arguments = new List<string>
            {
                "setup", "--mode", "system", "--matgate-url", account.ServerUrl, "--name", name, "--token-file", tokenFile, "--listen", "127.0.0.1", "--no-firewall",
                "--root", "Home=" + Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            };
            arguments.AddRange(OperatingSystem.IsWindows() ? ["--powershell"] : ["--shell", "--user", Environment.UserName]);
            return await SaidHere(() => Task.Run(() => ElevatedAgent.RunAsync(program.Path, arguments, cancellationToken, program.Sha256, Log.Info), cancellationToken));
        }
        finally
        {
            ElevatedAgent.DeleteSecretFile(tokenFile, Log.Info);
        }
    }

    private static async Task<bool> IsOnlineAsync(Guid accountId, Guid connectionId, CancellationToken cancellationToken)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try
            {
                if ((await MatgateAgents.StatusAsync(accountId, connectionId, cancellationToken)).IsOnline)
                {
                    return true;
                }
            }
            catch (BusinessException exception)
            {
                Log.Info($"Agent setup: {exception.Message}");
            }

            if (started.Elapsed >= OnlineWait)
            {
                return false;
            }

            await Task.Delay(OnlinePoll, cancellationToken);
        }
    }

    // With a checksum macOS runs a copy (ElevatedAgent.MacShellCommand): an agent up to 0.28.1 that removes itself from its own folder ends halfway - it still needs the file it deleted.
    private static string? ChecksumOf(string program)
    {
        try
        {
            using var file = File.OpenRead(program);
            return Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Agent: {exception.Message}");
            return null;
        }
    }

    // It did not work out: the connection made for it goes again. What a setup left that stopped halfway can be removed with "Agent entfernen".
    private static async Task TakeBackAsync(Guid accountId, MatgateConnectionItem connection, bool isNew)
    {
        if (ElevatedAgent.IsInstalled)
        {
            SettingsService.UpdateAgent(new InstalledAgent { AccountId = accountId, ConnectionId = connection.Id });
        }

        if (!isNew)
        {
            return;
        }

        try
        {
            await MatgateService.DeleteConnectionAsync(accountId, connection.Id, CancellationToken.None);
        }
        catch (BusinessException exception)
        {
            Log.Warning($"Agent setup: connection {connection.Id} stays in Matgate: {exception.Message}");
        }
    }

    // What the shared installer says to a person, as this app says it.
    private static async Task<T> SaidHere<T>(Func<Task<T>> work)
    {
        try
        {
            return await work();
        }
        catch (AgentElevationDeclinedException)
        {
            throw new BusinessException(CoreLanguage.T("Ohne Administratorrechte geht es nicht. Es wurde nichts geändert.", "It does not work without administrator rights. Nothing was changed."));
        }
        catch (AgentSetupException exception)
        {
            throw new BusinessException(CoreLanguage.T(exception.Message, exception.English));
        }
    }
}
