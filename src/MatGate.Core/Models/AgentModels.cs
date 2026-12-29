namespace MatGate.Core.Models;

/// <summary>One thing an agent offers this user: its screen, its files, or a program in a terminal (Matgate's <c>GET /app/api/agent/&lt;id&gt;</c>).</summary>
/// <param name="Kind">Screen, Files or Terminal.</param>
/// <param name="Id">The agent's name for it ("claude", "powershell"): a terminal is opened by it.</param>
/// <param name="Title">The agent's title of it ("PowerShell").</param>
/// <param name="WatchOnly">The screen may only be watched.</param>
public sealed record AgentService(ConnectionKind Kind, string Id, string Title, bool WatchOnly = false);

/// <summary>Whether an agent answers, what its computer is and what of it this user may open - in the order it is opened: screen, files, terminals.</summary>
public sealed record AgentStatus
{
    public bool IsOnline { get; init; }

    /// <summary>Not online because it does not connect itself to Matgate right now (else: Matgate cannot reach it).</summary>
    public bool IsNotConnected { get; init; }

    public string Machine { get; init; } = "";

    /// <summary>"windows", "macos", "linux".</summary>
    public string Platform { get; init; } = "";

    public string Version { get; init; } = "";

    public IReadOnlyList<AgentService> Services { get; init; } = [];
}

/// <summary>What a session of an agent shows: the service, and what the agent is (its other services can be opened from there).</summary>
/// <param name="Name">The name of the agent's connection; the session's own name says the service as well.</param>
public sealed record AgentSession(AgentService Service, AgentStatus Status, string Name);

/// <summary>A monitor of an agent's computer.</summary>
public sealed record AgentMonitor(int Index, int Width, int Height, bool IsPrimary);

/// <summary>The monitors of an agent's computer and the one shown now.</summary>
/// <param name="Shown">The index of the one shown, <see cref="All"/> for all in one picture.</param>
/// <param name="OffersAll">The agent can show all of them in one picture.</param>
public sealed record AgentMonitors(IReadOnlyList<AgentMonitor> List, int Shown, bool OffersAll)
{
    public const int All = Mat.Remote.Contracts.Desk.ScreenFrames.AllMonitors;

    public static readonly AgentMonitors None = new([], 0, false);
}

/// <summary>The agent this app installed on this computer: for which account, and the connection made for it there.</summary>
public sealed record InstalledAgent
{
    public Guid AccountId { get; init; }

    public Guid ConnectionId { get; init; }
}
