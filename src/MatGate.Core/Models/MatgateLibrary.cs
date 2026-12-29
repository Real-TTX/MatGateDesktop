namespace MatGate.Core.Models;

/// <summary>
/// The library of a Matgate account as Matgate's app API gives it (<c>GET /app/api/library</c>): the connections the user may work in
/// (RDP, VNC, SSH; files, websites and databases from Matgate 0.59), with their folders - never a password. Kept per computer (matgate/&lt;account&gt;.json) so the list is there offline;
/// read-only here, a connection can be taken over into the own library.
/// </summary>
public sealed record MatgateLibrary
{
    public string Revision { get; init; } = "";

    public MatgateLibraryUser User { get; init; } = new();

    public List<MatgateFolderItem> Folders { get; init; } = [];

    public List<MatgateConnectionItem> Connections { get; init; } = [];
}

public sealed record MatgateLibraryUser
{
    public Guid Id { get; init; }

    public string UserName { get; init; } = "";

    public string DisplayName { get; init; } = "";

    /// <summary>May create connections of their own in Matgate ("Verbindungen anlegen").</summary>
    public bool CanCreatePrivate { get; init; }

    /// <summary>May create shared connections in Matgate ("Verbindungen verwalten").</summary>
    public bool CanCreateShared { get; init; }

    public bool CanCreate => CanCreatePrivate || CanCreateShared;
}

/// <summary>
/// A connection in Matgate as MatGate creates or changes it (Matgate's <c>POST/PUT /app/api/connections</c>): only what the connection
/// IS, and (from 0.103 on) a new password or key for it, which only travels there and is never kept here - no tunnel, no permission.
/// </summary>
public sealed record MatgateConnectionDraft
{
    public string Name { get; init; } = "";

    public ConnectionProtocol Protocol { get; init; } = ConnectionProtocol.Rdp;

    public string Host { get; init; } = "";

    /// <summary>0: the protocol's default port.</summary>
    public int Port { get; init; }

    public string UserName { get; init; } = "";

    /// <summary>RDP only.</summary>
    public string Domain { get; init; } = "";

    /// <summary>"Labor/Linux"; empty: none.</summary>
    public string Folder { get; init; } = "";

    public string Notes { get; init; } = "";

    /// <summary>Matgate's layout name ("de-de-qwertz").</summary>
    public string KeyboardLayout { get; init; } = "de-de-qwertz";

    public bool IgnoreCertificate { get; init; } = true;

    /// <summary>A website: its address.</summary>
    public string Url { get; init; } = "";

    /// <summary>Files: the folder it starts in.</summary>
    public string RootPath { get; init; } = "";

    /// <summary>Databases: the database.</summary>
    public string Database { get; init; } = "";

    /// <summary>New ones: shared with others in Matgate ("Verbindungen verwalten") instead of the user's own.</summary>
    public bool Shared { get; init; }

    /// <summary>The password Matgate keeps for it: null leaves it as it is, "" removes it. Never stored, logged or read back.</summary>
    public string? Password { get; init; }

    /// <summary>SSH and SFTP: the private key Matgate keeps for it (null, "" as the password).</summary>
    public string? PrivateKey { get; init; }

    /// <summary>Not the record's own text: that would spell out password and key.</summary>
    public override string ToString() => $"{Name} ({Protocol})";

    public static MatgateConnectionDraft Of(MatgateConnectionItem item) => new()
    {
        Name = item.Name,
        Protocol = item.ProtocolKind ?? ConnectionProtocol.Rdp,
        Host = item.Host,
        Port = item.Port,
        UserName = item.UserName,
        Domain = item.Domain,
        Folder = item.Folder,
        Notes = item.Notes,
        KeyboardLayout = item.KeyboardLayout.Length > 0 ? item.KeyboardLayout : "de-de-qwertz",
        IgnoreCertificate = item.IgnoreCertificate,
        Url = item.Url,
        RootPath = item.RootPath,
        Database = item.Database,
        Shared = !item.IsPrivate,
    };
}

/// <summary>A folder of Matgate: "Labor/Linux" (Path), "Linux" (Name), "Labor" (Parent).</summary>
public sealed record MatgateFolderItem
{
    public string Path { get; init; } = "";

    public string Name { get; init; } = "";

    public string Parent { get; init; } = "";
}

/// <summary>A connection in Matgate.</summary>
public sealed record MatgateConnectionItem
{
    public Guid Id { get; init; }

    public string Name { get; init; } = "";

    /// <summary>"rdp", "vnc", "ssh", "sftp", "ftp", "smb", "webdav", "website", "mssql", "mysql", "postgres", "agent".</summary>
    public string Protocol { get; init; } = "";

    public string Host { get; init; } = "";

    public int Port { get; init; }

    public string UserName { get; init; } = "";

    public string Domain { get; init; } = "";

    /// <summary>The folder path ("Labor/Linux"); empty: none.</summary>
    public string Folder { get; init; } = "";

    public string Notes { get; init; } = "";

    /// <summary>What the user may do in Matgate: ReadOnly (watch, as a session on Matgate only), Connect, Edit, Manage.</summary>
    public string Level { get; init; } = "";

    /// <summary>Matgate allows deleting it (Manage, or a server manager for a shared one).</summary>
    public bool CanDelete { get; init; }

    /// <summary>Only to watch: opens as a session on Matgate, which passes no key and no pointer on.</summary>
    public bool IsWatchOnly => Level == "ReadOnly";

    /// <summary>Name, address, user, folder may be changed from here.</summary>
    public bool CanEdit => Level is "Edit" or "Manage";

    /// <summary>Matgate's layout name ("de-de-qwertz").</summary>
    public string KeyboardLayout { get; init; } = "";

    public bool IgnoreCertificate { get; init; } = true;

    /// <summary>Matgate has a password or key for it - which stays in Matgate.</summary>
    public bool HasStoredLogin { get; init; }

    /// <summary>The connection itself has a password in Matgate (told from 0.103 on).</summary>
    public bool HasPassword { get; init; }

    /// <summary>The connection itself has a private key in Matgate (told from 0.103 on).</summary>
    public bool HasPrivateKey { get; init; }

    /// <summary>The credentials stored in Matgate it signs in with; user, password and key then come from there. Empty: none.</summary>
    public string CredentialName { get; init; } = "";

    public bool UsesCredential => CredentialName.Length > 0;

    /// <summary>The user's own connection in Matgate.</summary>
    public bool IsPrivate { get; init; }

    /// <summary>A website: its address.</summary>
    public string Url { get; init; } = "";

    /// <summary>Files: the folder it starts in.</summary>
    public string RootPath { get; init; } = "";

    /// <summary>Databases: the database.</summary>
    public string Database { get; init; } = "";

    public ConnectionProtocol? ProtocolKind => ConnectionKinds.FromMatgateName(Protocol);
}
