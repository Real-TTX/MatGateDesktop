using Avalonia.Threading;
using MatGate.Core.Business;
using MatGate.Core.Infrastructure;
using MatGate.Sessions;

namespace MatGate;

/// <summary>
/// When to look for updates and what to do with one: check shortly after start and every 6 hours (when enabled),
/// install on its own with "full auto update" - never while a session is connected, it would end with MatGate -, otherwise only point to
/// it (tray, settings).
/// </summary>
internal static class UpdateCoordinator
{
    private static readonly DispatcherTimer Timer = new() { Interval = UpdateService.CheckInterval };

    /// <summary>Looks every minute whether the sessions an update waits for have ended.</summary>
    private static readonly DispatcherTimer WaitTimer = new() { Interval = TimeSpan.FromMinutes(1) };

    private static UpdateManifest? _waiting;
    private static bool _quiet;

    /// <summary>Raised on the UI thread with the newest result.</summary>
    public static event EventHandler<UpdateCheckResult>? Checked;

    public static void Start()
    {
        if (!UpdateService.CanUpdate)
        {
            return;
        }

        Timer.Tick += async (_, _) => await CheckInBackgroundAsync();
        Timer.Start();
        WaitTimer.Tick += async (_, _) => await InstallWhenQuietAsync();

        // The first check waits a bit: the sign-in has more important things to do.
        DispatcherTimer.RunOnce(() => _ = CheckInBackgroundAsync(), TimeSpan.FromSeconds(45));
    }

    public static async Task<UpdateCheckResult> CheckAsync()
    {
        var result = await UpdateService.CheckAsync();
        Checked?.Invoke(null, result);
        return result;
    }

    /// <summary>
    /// Downloads and starts the installation, then ends MatGate; the update starts it again - with its window when the update was asked
    /// for there (<paramref name="showWindow"/>) or the window was open, else quietly in the tray. Nobody asked for it
    /// (<paramref name="automatic"/>): not when a session was opened while it downloaded - then false.
    /// </summary>
    public static async Task<bool> InstallAsync(UpdateManifest manifest, IProgress<double>? progress = null, bool showWindow = false, bool automatic = false)
    {
        if (!await UpdateService.DownloadAndStartInstallerAsync(manifest, progress, showWindowAfter: showWindow || App.Instance.IsMainWindowShown,
                mayStart: automatic ? () => !SessionHub.IsAnyConnected : null))
        {
            return false;
        }

        App.Instance.ExitApplication();
        return true;
    }

    private static async Task CheckInBackgroundAsync()
    {
        // The new version could not start while the display of a Mac sleeps: the update waits for it, and this one works through the night.
        if (MatDesktop.MatDisplay.PostponeUntilOn(CheckInBackgroundAsync))
        {
            return;
        }

        var settings = SettingsService.Get();
        if (!settings.CheckForUpdates)
        {
            return;
        }

        try
        {
            var result = await CheckAsync();
            if (result is { IsUpdateAvailable: true, Manifest: { } manifest } && settings.InstallUpdatesAutomatically && UpdateService.MayInstallAutomatically(manifest))
            {
                await InstallOrWaitAsync(manifest);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or Core.Models.BusinessException)
        {
            Log.Warning($"Automatic update failed: {exception.Message}");
        }
    }

    /// <summary>The version that waits for the open sessions to end (tests).</summary>
    internal static UpdateManifest? Waiting => _waiting;

    /// <summary>What installs an update on its own (tests put a stand-in here).</summary>
    internal static Func<UpdateManifest, Task<bool>> Installer { get; set; } = manifest => InstallAsync(manifest, automatic: true);

    /// <summary>Installs at once when nothing is connected, else as soon as the last session has ended.</summary>
    internal static async Task InstallOrWaitAsync(UpdateManifest manifest)
    {
        _waiting = null;
        WaitTimer.Stop();
        if (!SessionHub.IsAnyConnected)
        {
            Log.Info($"Full auto update: installing {manifest.Version}");
            if (await Installer(manifest))
            {
                return;
            }
        }

        Log.Info($"Full auto update: {manifest.Version} waits for the open sessions");
        _waiting = manifest;
        _quiet = false;
        WaitTimer.Start();
    }

    /// <summary>One look: quiet twice in a row installs - a session that is just connecting again is not an ended one.</summary>
    internal static async Task InstallWhenQuietAsync()
    {
        if (_waiting is not { } manifest)
        {
            WaitTimer.Stop();
            return;
        }

        if (SessionHub.IsAnyConnected || !_quiet)
        {
            _quiet = !SessionHub.IsAnyConnected;
            return;
        }

        if (!SettingsService.Get().InstallUpdatesAutomatically)
        {
            _waiting = null;
            return;
        }

        try
        {
            await InstallOrWaitAsync(manifest);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or Core.Models.BusinessException)
        {
            Log.Warning($"Automatic update failed: {exception.Message}");
        }
    }
}
