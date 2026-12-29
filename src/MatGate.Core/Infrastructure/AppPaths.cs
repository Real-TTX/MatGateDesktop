namespace MatGate.Core.Infrastructure;

/// <summary>
/// Where MatGate keeps its files. Program files and user data are separate: updates and uninstalling never touch the
/// user data unless the user decides so.
///   Windows: %LocalAppData%\MatGate (library, vault, settings, updates, logs)
///   macOS:   ~/Library/Application Support/MatGate
/// </summary>
public static class AppPaths
{
    /// <summary>Developers can point MatGate to a separate folder (sample data, screenshots) with this variable.</summary>
    public const string DataDirectoryVariable = "MATGATE_DATA_DIR";

    private static string? _dataDirectoryOverride = NullIfEmpty(Environment.GetEnvironmentVariable(DataDirectoryVariable));

    public static string DataDirectory => _dataDirectoryOverride ?? Path.Combine(UserFolder(), AppInfo.ProductName);

    /// <summary>Folders, connections, credentials (without passwords), tombstones and the sync marks.</summary>
    public static string LibraryFile => Path.Combine(DataDirectory, "library.json");

    /// <summary>The protected passwords of the vault (Windows: DPAPI values; macOS: empty, the Keychain has them). Never synced.</summary>
    public static string VaultFile => Path.Combine(DataDirectory, "vault.json");

    public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");

    public static string UpdateDirectory => Path.Combine(DataDirectory, "updates");

    public static string LogDirectory => Path.Combine(DataDirectory, "logs");

    /// <summary>Cisco's OpenH264 decoder, fetched on first use (H264Codec): a library of Cisco's, never part of MatGate's own files.</summary>
    public static string CodecDirectory => Path.Combine(DataDirectory, "codecs");

    /// <summary>The libraries of the Matgate accounts, one file each (read-only copies, per computer).</summary>
    public static string MatgateDirectory => Path.Combine(DataDirectory, "matgate");

    /// <summary>Files opened from a file connection (to view or edit them with their program); emptied when MatGate starts.</summary>
    public static string TemporaryDirectory => Business.LinuxFiles.TemporaryFolder(AppInfo.ProductName + (HasOverride ? "-" + Path.GetFileName(DataDirectory) : ""));

    /// <summary>The host keys of the SSH servers this computer trusts (per computer).</summary>
    public static string KnownHostsFile => Path.Combine(DataDirectory, "known_hosts.json");

    /// <summary>
    /// What terminal servers issue to this computer (Remote Desktop licences "per device") and the id they know it by. Never synced:
    /// both belong to this computer, and without them every start would use up another licence of the server.
    /// </summary>
    public static string RemoteDesktopLicenceDirectory => Path.Combine(DataDirectory, "rdp-licenses");

    /// <summary>Where the password of a new agent waits for its setup, in a file only this user can read; the setup deletes it (AgentSetup).</summary>
    public static string SecretFileDirectory => Path.Combine(DataDirectory, "tmp");

    /// <summary>True when a developer or a test pointed MatGate to its own folder: it is then its own instance.</summary>
    public static bool HasOverride => _dataDirectoryOverride is not null;

    /// <summary>Tests use a temporary folder.</summary>
    internal static void UseDirectoryForTests(string? directory) => _dataDirectoryOverride = directory;

    private static string UserFolder() => OperatingSystem.IsMacOS()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support")
        : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
