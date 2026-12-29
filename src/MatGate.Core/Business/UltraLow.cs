using MatGate.Core.Models;

namespace MatGate.Core.Business;

/// <summary>
/// "Ultra sparsam" (Matgate 0.105: half the resolution, made smaller by Matgate; an older one takes it as "auto"): only for a session on Matgate, and kept on this
/// computer - the library every device shares has no name for it, and installed versions would not read one (<see cref="LooseQualityConverter"/> is newer than they are).
/// </summary>
public static class UltraLow
{
    public const string Name = "ultra";

    /// <summary>Only the video is made smaller, so not where there is no decoder (Linux).</summary>
    public static bool IsOffered(RemoteConnection connection) =>
        H264Codec.IsSupported && connection.Via == ConnectVia.Matgate && connection.SessionOnMatgate && !connection.Protocol.IsDesk() && !connection.Protocol.IsAgent();

    public static bool IsChosen(RemoteConnection connection) => IsOffered(connection) && SettingsService.Get().UltraLowConnections.Contains(connection.Id);

    public static void Choose(Guid connection, bool on)
    {
        if (SettingsService.Get().UltraLowConnections.Contains(connection) != on)
        {
            SettingsService.Update(settings => settings with
            {
                UltraLowConnections = on ? [.. settings.UltraLowConnections, connection] : [.. settings.UltraLowConnections.Where(id => id != connection)],
            });
        }
    }
}
