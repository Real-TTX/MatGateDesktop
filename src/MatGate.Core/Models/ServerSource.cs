using Mat.Remote.Contracts.Desk;

namespace MatGate.Core.Models;

/// <summary>What a server is in the menu: a MatGate server (gateway with a library - and, from 0.66 on, a desk server as well) or only a desk server (MatDesk).</summary>
public enum ServerSourceKind
{
    Matgate = 0,
    Desk = 1,
}

/// <summary>The pages of a desk server in the menu: a new connection by Desk-ID, the waiting queue, the own computers, the invitations.</summary>
public enum DeskView
{
    NewConnection = 0,
    Queue = 1,
    Computers = 2,
    Invites = 3,
}

/// <summary>
/// A server as the menu shows it: ONE entry per address, made of what this computer keeps for it - the <see cref="MatgateAccount"/> (gateway, library;
/// app <c>thixgate</c>) and the <see cref="DeskAccount"/> (Desk-API v1; app <c>thixdesk</c>, the Desk-API takes no other token). A MatGate server
/// has both, a MatDesk only the desk part. Nothing of it is stored as such: <see cref="Business.ServerSources"/> puts the two together by their address,
/// so the settings of earlier versions (separate lists) stay as they are.
/// </summary>
public sealed record ServerSource
{
    /// <summary>The id of the entry: the Matgate account's, else the desk account's.</summary>
    public Guid Id => Matgate?.Id ?? Desk?.Id ?? Guid.Empty;

    public MatgateAccount? Matgate { get; init; }

    public DeskAccount? Desk { get; init; }

    public string Name => Matgate?.Name ?? Desk?.Name ?? "";

    public string ServerUrl => Matgate?.ServerUrl ?? Desk?.ServerUrl ?? "";

    /// <summary>A MatGate server (the Matgate part, or a desk server that says it is a Matgate), else a desk server only.</summary>
    public ServerSourceKind Kind => Matgate is not null || Desk?.Kind == DeskApi.KindMatgate ? ServerSourceKind.Matgate : ServerSourceKind.Desk;

    /// <summary>Every part this computer has for the server is signed in.</summary>
    public bool IsSignedIn => (Matgate is null || Matgate.IsSignedIn) && (Desk is null || Desk.IsSignedIn) && (Matgate is not null || Desk is not null);

    /// <summary>At least one part is signed in.</summary>
    public bool IsPartlySignedIn => Matgate?.IsSignedIn == true || Desk?.IsSignedIn == true;

    /// <summary>The library of the MatGate server can be read (its part is signed in).</summary>
    public bool HasLibrary => Matgate?.IsSignedIn == true;

    /// <summary>The desk pages can be used (the desk part is signed in).</summary>
    public bool HasDesk => Desk?.IsSignedIn == true;

    /// <summary>The name the server shows for the signed-in user (either part).</summary>
    public string UserName => Matgate is { IsSignedIn: true } matgate ? matgate.UserName : Desk?.UserName ?? "";

    public string DisplayName => Matgate is { IsSignedIn: true, DisplayName.Length: > 0 } matgate ? matgate.DisplayName : Desk?.DisplayName is { Length: > 0 } name ? name : UserName;

    /// <summary>The version the server answered last (the Matgate part's, else the desk part's).</summary>
    public string Version => Matgate?.LastVersion is { Length: > 0 } version ? version : Desk?.Version ?? "";

    public bool Has(string deskFeature) => Desk?.Features.Contains(deskFeature, StringComparer.Ordinal) == true;
}

/// <summary>What an address answered: a MatGate server (<c>/health</c>), a desk server (<c>/app/api/desk/info</c>), both, or neither (the message says why).</summary>
public sealed record ServerSourceCheck(bool IsMatgate, string MatgateVersion, DeskInfo? Desk, string Message)
{
    public bool IsDesk => Desk is not null;

    public bool IsServer => IsMatgate || IsDesk;
}

/// <summary>The waiting queue of a desk server as last read (<c>GET /app/api/desk/sessions</c>, the hosts of the kind "quick").</summary>
public sealed record DeskQueue(IReadOnlyList<DeskSessionEntry> Entries, DateTimeOffset Fetched, string? Error = null)
{
    public int Count => Entries.Count;
}

/// <summary>
/// One of the own computers of a desk server: an installed device (<c>GET /app/api/desk/devices</c>, "Unbeaufsichtigter Zugriff") and/or a saved computer
/// (<c>GET /app/api/desk/computers</c>, feature "computers"); the same Desk-ID is one row.
/// </summary>
public sealed record DeskComputer
{
    public string DeskId { get; init; } = "";

    public string Name { get; init; } = "";

    public string Os { get; init; } = "";

    /// <summary>Online now (a device's agent is connected, or the host is in the waiting queue); null: not known (a saved computer only).</summary>
    public bool? Online { get; init; }

    /// <summary>An installed device of the account (unattended access).</summary>
    public bool IsDevice { get; init; }

    /// <summary>A saved computer of the account's list.</summary>
    public bool IsSaved { get; init; }

    /// <summary>The group of a device ("Assigned" = group) or of a saved computer.</summary>
    public string Group { get; init; } = "";

    public string Note { get; init; } = "";

    /// <summary>The mode the saved computer wants ("view" / "control"), else null.</summary>
    public string? Mode { get; init; }

    public DateTimeOffset? LastSeen { get; init; }
}
