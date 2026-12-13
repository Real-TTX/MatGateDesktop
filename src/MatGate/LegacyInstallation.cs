using MatDesktop;
using MatGate.Core.Business;
using MatGate.Core.Infrastructure;
using MatGate.Core.Models;

namespace MatGate;

/// <summary>
/// MatGate was called ThixGate until 0.4.83 (exe, setup, bundle info.schmoldt.thixgate, folders, manifest thixgate-update.json). An installed ThixGate still asks
/// thixgate-update.json: the desktop workflow writes it as a copy of matgate-update.json, so its updater installs MatGate (Windows: MatGateSetup.exe --update; macOS: MatGate.app
/// in the place of ThixGate.app). Here MatGate takes over what the old one leaves (MatDesktop's <see cref="MatLegacyInstall"/>):
///  - <see cref="ChoicesForFirstInstall"/>: the first install keeps ThixGate's autostart and desktop shortcut.
///  - <see cref="TakeOver"/> (every start of the installed MatGate): macOS moves ThixGate.app to MatGate.app first; then a running ThixGate ends, its data folder (settings and
///    everything else in it) moves to MatGate's once, and its autostart, shortcuts, uninstall entry, program folder or bundle go.
/// The secrets (device tokens, keys, passwords) are read with ThixGate's DPAPI entropy or Keychain service when MatGate's do not open them (TokenStore).
/// </summary>
internal static class LegacyInstallation
{
    public static readonly MatLegacyNames Names = new("ThixGate", "MatGate", "info.schmoldt.thixgate")
    {
        OldProgramFolderOnPath = true,
    };

    private static MatLegacyInstall Legacy => new(Names, AppPaths.DataDirectory, log: Log.Info);

    /// <summary>Only the installed MatGate (never a development run, one with its own data folder, the self test or a snapshot).</summary>
    public static bool AppliesTo(string executablePath) =>
        !AppPaths.HasOverride && !AppInfo.IsLocalBuild &&
        (OperatingSystem.IsWindows() ? InstallService.IsInstalledExecutable(executablePath) : OperatingSystem.IsMacOS() && MatLegacyInstall.BundleOf(executablePath) is not null);

    /// <summary>Windows: the install options of a first install, ThixGate's autostart, desktop shortcut and automatic updates where the command line says nothing.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static InstallChoices? ChoicesForFirstInstall(InstallChoices? choices)
    {
        if (InstallService.IsInstalled)
        {
            return choices;
        }

        var legacy = Legacy;
        var (desktopShortcut, autostart) = legacy.ChoicesOfOldInstallation();
        // the automatic updates as ThixGate had them (its settings were taken over just before)
        bool? updates = legacy.EarlierAdoption == MatLegacyAdoption.Adopted ? SettingsService.Get().InstallUpdatesAutomatically : null;
        return desktopShortcut is null && autostart is null && updates is null
            ? choices
            : (choices ?? new InstallChoices()).Over(new InstallChoices(desktopShortcut, autostart, updates));
    }

    /// <summary>
    /// Windows, the setup before a first install (quiet, "--update" from ThixGate's updater, or the assistant): the install writes settings.json (the automatic
    /// updates), which would count as data of MatGate's own, so ThixGate's data is taken over first.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static void AdoptBeforeFirstInstall()
    {
        if (AppPaths.HasOverride || AppInfo.IsLocalBuild || InstallService.IsInstalled)
        {
            return;
        }

        Adopt(Legacy);
    }

    /// <summary>
    /// At the start of the installed MatGate, before anything reads the data folder. Returns false when MatGate must end now (macOS: it moves its bundle and opens again).
    /// The removal runs in the background (a folder in use is tried a few times).
    /// </summary>
    public static bool TakeOver(string executablePath)
    {
        if (!AppliesTo(executablePath))
        {
            return true;
        }

        var legacy = Legacy;
        if (OperatingSystem.IsMacOS() && legacy.OldBundleToRename(executablePath) is { } oldBundle)
        {
            legacy.StartRename(oldBundle, Path.Combine(Path.GetTempPath(), "matgate-rename"), Path.Combine(AppPaths.LogDirectory, "update.log"));
            return false;
        }

        Adopt(legacy);

        _ = Task.Run(() => legacy.RemoveOldInstallation(executablePath,
            enableAutostart: () =>
            {
                if (!AutostartService.IsEnabled())
                {
                    AutostartService.WriteEntry(executablePath);
                }
            },
            enableDesktopShortcut: () =>
            {
                if (OperatingSystem.IsWindows() && !InstallService.HasDesktopShortcut)
                {
                    InstallService.SetDesktopShortcut(true);
                }
            }));
        return true;
    }

    /// <summary>A running ThixGate ends, then its data folder moves here (once).</summary>
    private static void Adopt(MatLegacyInstall legacy)
    {
        legacy.StopOldProcesses();
        if (legacy.AdoptData(Path.GetFileName(AppPaths.SettingsFile), "library.json") == MatLegacyAdoption.Adopted)
        {
            SettingsStore.Reset();
        }
    }
}
