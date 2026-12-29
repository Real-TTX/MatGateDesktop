using MatCloud.Contract;
using Matgate.Agent.Install;
using MatGate.Core.Business;
using MatGate.Core.Infrastructure;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace MatGate.Tests;

/// <summary>
/// Every test gets its own data folder, an empty library, a token store in memory and no machine policies. Nothing a test does
/// touches the real data, settings, Keychain or registry.
/// </summary>
internal sealed class TestData : IDisposable
{
    public TestData()
    {
        Folder = Path.Combine(Path.GetTempPath(), "matgate-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        AppPaths.UseDirectoryForTests(Folder);
        SettingsStore.Reset();
        LibraryStore.Reset();
        MatgateStore.Reset();
        TokenStore.UseMemoryForTests(true);
        // no agent of this computer, no download of one and no question for administrator rights
        AgentPackage.HandlerForTests = () => throw new HttpRequestException("offline in tests");
        ElevatedAgent.InstalledProgramForTests = () => Path.Combine(Folder, "no-agent");
        ElevatedAgent.RunnerForTests = (_, _, _) => throw new InvalidOperationException("no setup in tests");
        H264Codec.ResetForTests();
        H264Codec.FetchForTests = (_, _) => throw new HttpRequestException("offline in tests"); // tiles, unless a test brings the decoder
        CloudHandoff.Folder = Path.Combine(Folder, "handoff"); // never the sign-in a real MatLauncher left
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        CloudClient.HandlerForTests = null;
        MatgateService.HandlerForTests = null;
        DeskServers.HandlerForTests = null;
        ServerSources.ForgetAllForTests();
        MatgateRelay.ConnectForTests = null;
        ResetLan();
        CloudSyncService.ResetForTests();
    }

    public string Folder { get; }

    private static void ResetLan()
    {
        Mat.Remote.Contracts.Desk.DeskLanAddresses.AllowLoopback = false;
        MatgateScreen.OpenLanListener = () => null; // never a port in the local network: the firewall of this computer would ask
        MatgateScreen.PyrowaveProblem = () => "no PyroWave in tests";
        MatgateScreen.LanOfferWait = TimeSpan.FromSeconds(15);
    }

    public void Dispose()
    {
        AgentPackage.HandlerForTests = null;
        ElevatedAgent.InstalledProgramForTests = null;
        H264Codec.ResetForTests();
        CloudSyncService.Stop();
        MatgateRelay.CloseAll();
        ResetLan();
        MatgateRelay.ConnectForTests = null;
        CloudClient.HandlerForTests = null;
        MatgateService.HandlerForTests = null;
        DeskServers.HandlerForTests = null;
        ServerSources.ForgetAllForTests();
        AccessPolicy.UsePolicyReaderForTests(null);
        TokenStore.UseMemoryForTests(false);
        CloudHandoff.Folder = CloudHandoff.DefaultFolder();
        SettingsStore.Reset();
        LibraryStore.Reset();
        MatgateStore.Reset();
        AppPaths.UseDirectoryForTests(null);
        AppClock.Pin(null);
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
