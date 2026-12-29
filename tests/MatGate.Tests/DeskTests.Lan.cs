using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent;
using Matgate.Agent.Desk;
using Matgate.Display.Video;
using MatGate.Core.Business;

namespace MatGate.Tests;

/// <summary>
/// PyroWave over a direct connection in the local network (step 15 of Matgate's docs/thixdesk-plan.md), the viewer's side: the fake plays the server and the other
/// computer on 127.0.0.1, so no firewall asks. Where PyroWave runs (a graphics card) a real picture is sent; elsewhere one the decoder cannot open.
/// </summary>
public sealed partial class DeskTests
{
    private static void LanOnLoopback(bool listen = true)
    {
        SettingsService.Update(settings => settings with { SessionPyrowave = true });
        DeskLanAddresses.AllowLoopback = true;
        MatgateScreen.OpenLanListener = () => listen ? DeskLanListener.Open(["127.0.0.1"], IPAddress.Loopback) : null;
        MatgateScreen.PyrowaveProblem = () => null;
    }

    private static async Task<DeskLanRequest> LanRequestAsync(OpenSession session)
    {
        var (op, data) = await FakeScreenServer.Receive(session.Far).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(DeskLanOps.Request, op);
        return data.Deserialize<DeskLanRequest>(DeskApi.Json)!;
    }

    private static JsonObject Monitor(string picture) => new() { ["width"] = 128, ["height"] = 64, ["picture"] = picture };

    private static (JsonObject Data, byte[] Payload) WhiteTile(long sequence) =>
        (new() { ["seq"] = sequence, ["format"] = ScreenTiles.Format, ["x"] = 0, ["y"] = 0, ["width"] = 1, ["height"] = 1, ["screenWidth"] = 128, ["screenHeight"] = 64 },
            ScreenTiles.Pack([255, 255, 255, 0], 4, 0, 0, 1, 1));

    private static byte FirstByte(MatgateScreen screen)
    {
        byte value = 0;
        screen.WithFrame((pixels, _, _, _) => value = pixels[0]);
        return value;
    }

    [Fact]
    public async Task PicturesAndInputGoOverTheDirectConnectionAndBackToTheServerWhenItEnds()
    {
        using var data = new TestData();
        LanOnLoopback();
        using var server = FakeScreenServer.Install();
        var session = await OpenAsync(DeskConnection(await SignedInAsync(new FakeDeskServer())), server);
        await using var screen = session.Screen;

        var request = await LanRequestAsync(session);
        Assert.Equal(session.Session, request.Session);
        Assert.Null(request.Listen!.Problem());

        // The other computer does not listen (an installed agent as a desk device): it dials.
        await session.Send(DeskLanOps.Offer, []);
        using var host = await DeskLan.DialAsync(request.Listen, session.Session, CancellationToken.None);
        Assert.NotNull(host);
        await session.Send(DeskLanOps.State, new() { ["state"] = DeskLanStates.Direct });
        await session.Send("screen.monitor", Monitor(DeskApi.PicturePyrowave));
        await session.WaitAsync(() => screen.DirectPeer == "127.0.0.1" && screen.LanNote is null);

        byte[] payload = [4, 0, 0, 0, 1, 2, 3, 4];
        if (Pyrowave.Available)
        {
            using var encoder = new PyrowaveEncoder(128, 64);
            var nv12 = new byte[128 * 64 * 3 / 2];
            Array.Fill(nv12, (byte)120);
            payload = encoder.Encode(nv12, Pyrowave.BytesPerPicture(128, 64, 200_000_000, 60));
        }

        await host.SendAsync(new AgentFrame
        {
            Kind = "evt",
            Op = "screen.video",
            Data = new JsonObject { ["seq"] = 7L, ["width"] = 128, ["height"] = 64, ["picture"] = DeskApi.PicturePyrowave },
            Payload = payload,
        });
        var ack = await host.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(("screen.ack", 7L, session.Session), (ack!.Op, ack.Long("seq"), ack.Text("session")));

        if (Pyrowave.Available)
        {
            Assert.True(screen.IsDirect);
            Assert.Equal("PyroWave, direkt im LAN mit 127.0.0.1", screen.PictureText);
            Assert.InRange(FirstByte(screen), 100, 140);

            // A tile that was still on its way over the server is older than the picture shown: acknowledged, not drawn.
            var late = WhiteTile(8);
            await FakeScreenServer.Send(session.Far, ScreenTiles.Op, late.Data, late.Payload);
            Assert.Equal(8, (await host.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(10)))!.Long("seq"));
            Assert.InRange(FirstByte(screen), 100, 140);
        }

        screen.Input(new JsonObject { ["type"] = "move", ["x"] = 10.0 });
        var input = await host.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("screen.input", input!.Op);

        // The end: the other computer closes it and sends tiles again; they are drawn, and everything goes over the server.
        host.Dispose();
        await session.Send("screen.monitor", Monitor(DeskApi.PictureTiles));
        var tile = WhiteTile(9);
        await FakeScreenServer.Send(session.Far, ScreenTiles.Op, tile.Data, tile.Payload);
        var again = await FakeScreenServer.Receive(session.Far).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(("screen.ack", 9L), (again.Op, again.Data["seq"]!.GetValue<long>()));
        Assert.Equal(255, FirstByte(screen));
        await session.Send(DeskLanOps.State, new() { ["state"] = DeskLanStates.Ended, ["reason"] = DeskLanReasons.Lost });
        await session.WaitAsync(() => !screen.IsDirect && screen.LanNote == DeskLanWords.Reason(DeskLanReasons.Lost));
        Assert.Contains("PyroWave: die Direktverbindung ist abgerissen", screen.PictureText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheOtherComputerCanBeDialedAndARefusalIsSaidInWords()
    {
        using var data = new TestData();
        LanOnLoopback(listen: false);
        using var server = FakeScreenServer.Install();
        var session = await OpenAsync(DeskConnection(await SignedInAsync(new FakeDeskServer())), server);
        await using var screen = session.Screen;
        Assert.Null((await LanRequestAsync(session)).Listen);

        using var listener = DeskLanListener.Open(["127.0.0.1"], IPAddress.Loopback)!;
        var accepting = listener.AcceptAsync(session.Session, CancellationToken.None);
        await FakeScreenServer.Send(session.Far, DeskLanOps.Offer, JsonSerializer.SerializeToNode(new DeskLanOffer(session.Session, listener.Endpoint), DeskApi.Json)!.AsObject());
        using var connection = await accepting.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(connection);
        await session.WaitAsync(() => screen.DirectPeer is not null);

        await session.Send(DeskLanOps.State, new() { ["state"] = DeskLanStates.Unavailable, ["reason"] = DeskLanReasons.Codec });
        await session.WaitAsync(() => screen.DirectPeer is null && screen.LanNote == DeskLanWords.Reason(DeskLanReasons.Codec));
    }

    [Fact]
    public async Task WithoutTheSettingNothingIsAsked()
    {
        using var data = new TestData();
        LanOnLoopback();
        SettingsService.Update(settings => settings with { SessionPyrowave = false });
        using var server = FakeScreenServer.Install();
        var session = await OpenAsync(DeskConnection(await SignedInAsync(new FakeDeskServer())), server);
        await using var screen = session.Screen;
        await Task.Delay(100);
        await session.AssertNothingWasSentSoFarAsync();
        Assert.Equal("Kacheln (verlustfrei)", screen.PictureText);
    }

    [Fact]
    public async Task AnOlderProgramThatNeverAnswersIsSaidInWords()
    {
        using var data = new TestData();
        LanOnLoopback();
        MatgateScreen.LanOfferWait = TimeSpan.FromMilliseconds(200);
        using var server = FakeScreenServer.Install();
        var session = await OpenAsync(DeskConnection(await SignedInAsync(new FakeDeskServer())), server);
        await using var screen = session.Screen;
        await LanRequestAsync(session);
        await session.WaitAsync(() => screen.LanNote == DeskLanWords.HostWithout);
    }

    [Fact]
    public async Task AServerWithoutTheFeatureIsNotAskedForIt()
    {
        using var data = new TestData();
        LanOnLoopback();
        using var server = FakeScreenServer.Install();
        var old = new FakeDeskServer { Info = new(1, DeskApi.KindMatgate, "Alt", "0.80.0", true, [.. DeskApi.Features.Where(feature => feature != DeskApi.FeatureLan)]) };
        var session = await OpenAsync(DeskConnection(await SignedInAsync(old)), server);
        await using var screen = session.Screen;
        await session.WaitAsync(() => screen.LanNote == DeskLanWords.ServerWithout);
        await session.AssertNothingWasSentSoFarAsync();
    }

    [Fact]
    public void APictureOfAnotherSizeFillsTheFrameAndAnOddFrameKeepsItsPixels()
    {
        static byte[] Pixels(params byte[] values) => [.. values.SelectMany(value => new[] { value, value, value, value })];

        var doubled = new byte[4 * 2 * 4];
        MatgateScreen.CopyPicture(Pixels(1, 2), 2, 1, doubled, 4, 2);
        Assert.Equal(Pixels(1, 1, 2, 2, 1, 1, 2, 2), doubled);

        var odd = new byte[3 * 4];
        MatgateScreen.CopyPicture(Pixels(1, 2), 2, 1, odd, 3, 1);
        Assert.Equal(Pixels(1, 2, 0), odd);
    }
}
