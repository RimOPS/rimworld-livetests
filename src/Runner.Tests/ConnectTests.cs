using System.Net;
using System.Net.Sockets;
using NUnit.Framework;

namespace LiveTests.Runner.Tests;

/// <summary>Which loopback address Peer.ConnectAsync reaches a game's API on.</summary>
public class ConnectTests
{
    private static async Task<IPAddress> ConnectedAddress(int port)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var stream = (NetworkStream)await Peer.ConnectAsync(port, timeout.Token);
        return ((IPEndPoint)stream.Socket.RemoteEndPoint!).Address;
    }

    [Test]
    public async Task ConnectsToIPv4WhenBothAddressesListen()
    {
        Assume.That(Socket.OSSupportsIPv6);
        using var ipv4 = new TcpListener(IPAddress.Loopback, 0);
        ipv4.Start();
        var port = ((IPEndPoint)ipv4.LocalEndpoint).Port;
        using var ipv6 = new TcpListener(IPAddress.IPv6Loopback, port);
        ipv6.Start();
        Assert.That(await ConnectedAddress(port), Is.EqualTo(IPAddress.Loopback));
    }

    [Test]
    public async Task ConnectsToIPv6WhenIPv4Refuses()
    {
        Assume.That(Socket.OSSupportsIPv6);
        using var ipv6 = new TcpListener(IPAddress.IPv6Loopback, 0);
        ipv6.Start();
        Assert.That(await ConnectedAddress(((IPEndPoint)ipv6.LocalEndpoint).Port), Is.EqualTo(IPAddress.IPv6Loopback));
    }

    [Test]
    public void APortNothingListensOnIsRefused()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var refused = Assert.ThrowsAsync<SocketException>(() => ConnectedAddress(port));
        Assert.That(refused!.SocketErrorCode, Is.EqualTo(SocketError.ConnectionRefused));
    }
}
