using System.Net;
using MatGate.Core.Business;
using MatGate.Core.Models;

namespace MatGate.Tests;

/// <summary>macOS' "Lokales Netzwerk": which connections it can concern, which addresses are local, and when MatGate counts as kept out.</summary>
public sealed class LocalNetworkAccessTests : IDisposable
{
    public void Dispose()
    {
        LocalNetworkAccess.IsSubjectForTests = null;
        LocalNetworkAccess.SendForTests = null;
    }

    [Theory]
    [InlineData("10.10.255.224", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.255.254", true)]
    [InlineData("192.168.178.20", true)]
    [InlineData("169.254.12.1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fd12:3456::7", true)]
    [InlineData("::ffff:192.168.1.5", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("2a00:1450::1", false)]
    public void Only_addresses_of_the_local_network_count(string address, bool local) =>
        Assert.Equal(local, LocalNetworkAccess.IsLocal(IPAddress.Parse(address)));

    [Fact]
    public void Only_direct_connections_reach_the_local_network_from_this_computer()
    {
        var rdp = new RemoteConnection { Protocol = ConnectionProtocol.Rdp, Host = " PC-Terminal " };
        Assert.Equal("PC-Terminal", LocalNetworkAccess.DirectHost(rdp));
        Assert.Equal("nas", LocalNetworkAccess.DirectHost(rdp with { Protocol = ConnectionProtocol.Smb, Host = "nas" }));

        // Through a MatGate server the way goes to its relay or runs there; a desk connection to its desk server; a website is the browser's.
        Assert.Null(LocalNetworkAccess.DirectHost(rdp with { Via = ConnectVia.Matgate }));
        Assert.Null(LocalNetworkAccess.DirectHost(rdp with { Protocol = ConnectionProtocol.Desk }));
        Assert.Null(LocalNetworkAccess.DirectHost(rdp with { Protocol = ConnectionProtocol.Web }));
        Assert.Null(LocalNetworkAccess.DirectHost(rdp with { Host = "  " }));
    }

    [Fact]
    public async Task Kept_out_only_on_macOS_and_only_for_a_local_address_the_system_will_not_send_to()
    {
        var sent = new List<IPAddress>();
        LocalNetworkAccess.SendForTests = address =>
        {
            sent.Add(address);
            return false; // what macOS does without the permission
        };

        LocalNetworkAccess.IsSubjectForTests = () => false;
        Assert.False(await LocalNetworkAccess.IsBlockedAsync("10.10.255.224", CancellationToken.None));
        Assert.Empty(sent);

        LocalNetworkAccess.IsSubjectForTests = () => true;
        Assert.True(await LocalNetworkAccess.IsBlockedAsync("10.10.255.224", CancellationToken.None));
        Assert.True(await LocalNetworkAccess.IsBlockedAsync("[fe80::1]", CancellationToken.None));
        Assert.Equal([IPAddress.Parse("10.10.255.224"), IPAddress.Parse("fe80::1")], sent);

        // The internet and this computer itself are not the local network: not even tried.
        Assert.False(await LocalNetworkAccess.IsBlockedAsync("8.8.8.8", CancellationToken.None));
        Assert.False(await LocalNetworkAccess.IsBlockedAsync("127.0.0.1", CancellationToken.None));
        Assert.False(await LocalNetworkAccess.IsBlockedAsync("localhost", CancellationToken.None));
        Assert.Equal(2, sent.Count);

        // A name that does not resolve is the connection's to report.
        Assert.False(await LocalNetworkAccess.IsBlockedAsync("does-not-exist.invalid", CancellationToken.None));

        // Allowed: the datagram goes out.
        LocalNetworkAccess.SendForTests = _ => true;
        Assert.False(await LocalNetworkAccess.IsBlockedAsync("192.168.1.10", CancellationToken.None));
    }

    [Fact]
    public async Task The_real_probe_gets_through_where_the_rule_does_not_apply()
    {
        // Windows, Linux and a macOS test host (no bundle) send the datagram: a local address is not counted as kept out.
        LocalNetworkAccess.IsSubjectForTests = () => true;
        Assert.False(await LocalNetworkAccess.IsBlockedAsync("192.168.255.254", CancellationToken.None));
    }
}
