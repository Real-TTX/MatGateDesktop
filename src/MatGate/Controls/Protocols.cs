using MatGate.Core.Models;

namespace MatGate.Controls;

/// <summary>How a protocol looks in the UI: its name (one place for lists, forms, tray and session windows); its sign is <see cref="KindSign"/>.</summary>
public static class Protocols
{
    /// <summary>The choices of the form, in the order of <see cref="ConnectionProtocol"/>.</summary>
    public static IReadOnlyList<string> Names =>
    [
        "Remote Desktop (RDP)", "VNC", "SSH (Terminal)",
        T("SFTP (Dateien über SSH)", "SFTP (files over SSH)"), "FTP", T("SMB (Windows-Freigabe)", "SMB (Windows share)"), "WebDAV",
        "Website",
        "SQL Server", "MySQL / MariaDB", "PostgreSQL",
        T("Desk (Fernwartung: Desk-ID @ Konto)", "Desk (remote support: Desk ID @ account)"),
    ];

    /// <summary>The choices for a connection IN a Matgate: those of <see cref="Names"/> that Matgate keeps (a Desk connection is MatGate's own; an agent is not typed in, its setup creates it).</summary>
    public static IReadOnlyList<string> MatgateNames => [.. Names.Take((int)ConnectionProtocol.Desk)];

    /// <summary>What the connections of a Matgate can be filtered by, in the order of <see cref="MatgateFilterNames"/>.</summary>
    public static IReadOnlyList<ConnectionProtocol> MatgateFilter => [.. Enum.GetValues<ConnectionProtocol>().Where(protocol => !protocol.IsDesk())];

    public static IReadOnlyList<string> MatgateFilterNames => [.. MatgateNames, "MatGate Agent"];

    public static string NameOf(ConnectionProtocol protocol) => protocol switch
    {
        ConnectionProtocol.Vnc => "VNC",
        ConnectionProtocol.Ssh => "SSH",
        ConnectionProtocol.Sftp => "SFTP",
        ConnectionProtocol.Ftp => "FTP",
        ConnectionProtocol.Smb => "SMB",
        ConnectionProtocol.WebDav => "WebDAV",
        ConnectionProtocol.Web => "Website",
        ConnectionProtocol.MsSql => "SQL Server",
        ConnectionProtocol.MySql => "MySQL",
        ConnectionProtocol.Postgres => "PostgreSQL",
        ConnectionProtocol.Desk => "Desk",
        ConnectionProtocol.Agent => "Agent",
        _ => "RDP",
    };

    /// <summary>The address of a connection of a server, written the same way.</summary>
    public static string Address(MatgateConnectionItem item) =>
        Address(new RemoteConnection { Protocol = item.ProtocolKind ?? ConnectionProtocol.Rdp, Host = item.Host, Port = item.Port, Url = item.Url });

    /// <summary>"server.example.com" or "server.example.com:3390" (the port only when it is not the protocol's own).</summary>
    public static string Address(RemoteConnection connection) =>
        connection.Protocol == ConnectionProtocol.Agent && connection.Host.Length == 0 ? connection.Agent?.Status.Machine is { Length: > 0 } machine ? machine : "MatGate Agent" :
        connection.Protocol == ConnectionProtocol.Desk ? Mat.Remote.Contracts.Desk.DeskApi.FormatId(connection.Host) :
        connection.Protocol == ConnectionProtocol.Web && connection.Url.Length > 0 ? connection.Url
        : connection.Port > 0 && connection.Port != RemoteConnection.DefaultPort(connection.Protocol)
            ? (connection.Host.Contains(':') ? $"[{connection.Host}]:{connection.Port}" : $"{connection.Host}:{connection.Port}")
            : connection.Host;
}
