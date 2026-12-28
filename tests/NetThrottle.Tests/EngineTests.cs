using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using NetThrottle.Core.Models;
using NetThrottle.Core.RateLimiting;
using NetThrottle.Engine;

namespace NetThrottle.Tests;

public class EngineTests
{
    private static readonly string Me = Process.GetCurrentProcess().ProcessName + ".exe";

    [Fact]
    public void TokenBucket_SpreadsPacketsAtTheConfiguredRate()
    {
        var bucket = new TokenBucket(1_000_000); // burst 250 000

        Assert.True(bucket.TryReserve(250_000, out var first));
        Assert.Equal(TimeSpan.Zero, first);

        Assert.True(bucket.TryReserve(500_000, out var second));
        Assert.InRange(second.TotalSeconds, 0.3, 0.5);

        Assert.True(bucket.TryReserve(500_000, out var third));
        Assert.InRange((third - second).TotalSeconds, 0.3, 0.5);
    }

    [Fact]
    public void TokenBucket_RefusesOnlyWhenTheQueueIsFull_AndRecovers()
    {
        var bucket = new TokenBucket(1_000_000); // at most 2 000 000 waiting
        long accepted = 0;
        while (bucket.TryReserve(1500, out var delay))
        {
            accepted += 1500;
            Assert.InRange(delay.TotalSeconds, 0, 2.01);
            Assert.True(accepted < 10_000_000, "the queue has no end");
        }
        Assert.InRange(accepted, 2_000_000, 3_000_000);

        Thread.Sleep(50);
        Assert.True(bucket.TryReserve(1500, out _));
    }

    [Fact]
    public void TokenBucket_VerySlowLimit_StillLetsAWholePacketWait()
    {
        var bucket = new TokenBucket(125); // 1 Kbps
        Assert.True(bucket.TryReserve(1500, out var delay));
        Assert.InRange(delay.TotalSeconds, 10, 13);
        Assert.True(bucket.TryReserve(65_535, out _));
    }

    [Fact]
    public void DelayedSender_KeepsTheOrder()
    {
        var sent = new List<int>();
        using (var sender = new DelayedSender<int>(sent.Add, "test"))
        {
            for (int i = 0; i < 5000; i++)
                sender.Enqueue(i, TimeSpan.FromMilliseconds(50 + i / 100));
            Thread.Sleep(20);
            Assert.Empty(sent);
        }
        Assert.Equal(Enumerable.Range(0, 5000), sent);
    }

    [Fact]
    public void DelayedSender_SendsWhenDue_AndTheEarlierFirst()
    {
        var watch = Stopwatch.StartNew();
        var sent = new List<(string Name, double At)>();
        using var done = new CountdownEvent(2);
        using var sender = new DelayedSender<string>(name =>
        {
            sent.Add((name, watch.Elapsed.TotalMilliseconds));
            done.Signal();
        }, "test");

        sender.Enqueue("late", TimeSpan.FromMilliseconds(400));
        sender.Enqueue("early", TimeSpan.FromMilliseconds(100));
        Assert.True(done.Wait(TimeSpan.FromSeconds(20)));

        Assert.Equal(["early", "late"], sent.Select(s => s.Name));
        Assert.True(sent[0].At >= 99, $"sent after {sent[0].At} ms");
        Assert.True(sent[1].At >= 399, $"sent after {sent[1].At} ms");
    }

    [Fact]
    public void DelayedSender_FlushesWhatIsLeftWhenItCloses()
    {
        var sent = new List<int>();
        var watch = Stopwatch.StartNew();
        using (var sender = new DelayedSender<int>(sent.Add, "test"))
        {
            sender.Enqueue(1, TimeSpan.FromHours(1));
            sender.Enqueue(2, TimeSpan.FromHours(2));
        }
        Assert.Equal([1, 2], sent);
        Assert.True(watch.Elapsed < TimeSpan.FromMinutes(1));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    public void PortMap_FindsTheOwnerOfTcpAndUdpPorts(string address)
    {
        var ip = IPAddress.Parse(address);
        bool v6 = ip.AddressFamily == AddressFamily.InterNetworkV6;
        using var listener = new TcpListener(ip, 0);
        listener.Start();
        using var udp = new UdpClient(new IPEndPoint(ip, 0));

        var map = new ProcessPortMap();
        Assert.Equal(Me, map.ResolveProcessName(ProtocolKind.Tcp, v6, (ushort)((IPEndPoint)listener.LocalEndpoint).Port), ignoreCase: true);
        Assert.Equal(Me, map.ResolveProcessName(ProtocolKind.Udp, v6, (ushort)((IPEndPoint)udp.Client.LocalEndPoint!).Port), ignoreCase: true);
    }

    [Fact]
    public void PortMap_FindsADualStackSocketFromItsIPv4Traffic()
    {
        using var socket = new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp) { DualMode = true };
        socket.Bind(new IPEndPoint(IPAddress.IPv6Any, 0));

        var map = new ProcessPortMap();
        Assert.Equal(Me, map.ResolveProcessName(ProtocolKind.Udp, ipv6: false, (ushort)((IPEndPoint)socket.LocalEndPoint!).Port), ignoreCase: true);
    }

    [Fact]
    public void PortMap_SeesPortsOpenedLater()
    {
        var map = new ProcessPortMap(TimeSpan.FromMilliseconds(1));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Thread.Sleep(20);
        Assert.Equal(Me, map.ResolveProcessName(ProtocolKind.Tcp, ipv6: false, (ushort)((IPEndPoint)listener.LocalEndpoint).Port), ignoreCase: true);
    }

    [Fact]
    public void Parser_ReadsPortsOfBothIpVersions()
    {
        byte[] v4 = new byte[28];
        v4[0] = 0x45; v4[3] = 28; v4[9] = 17;
        v4[20] = 0x01; v4[21] = 0x02; v4[22] = 0x03; v4[23] = 0x04;
        Assert.Equal(28, PacketParser.TotalLength(v4));
        Assert.True(PacketParser.TryParse(v4, out var info));
        Assert.Equal(new PacketParser.PacketInfo(ProtocolKind.Udp, false, 0x0102, 0x0304), info);

        byte[] v6 = new byte[60];
        v6[0] = 0x60; v6[5] = 20; v6[6] = 6;
        v6[40] = 0x01; v6[41] = 0xBB; v6[42] = 0xC0; v6[43] = 0x01;
        Assert.Equal(60, PacketParser.TotalLength(v6));
        Assert.True(PacketParser.TryParse(v6, out info));
        Assert.Equal(new PacketParser.PacketInfo(ProtocolKind.Tcp, true, 443, 0xC001), info);

        Assert.False(PacketParser.TryParse(v4.AsSpan(0, 21), out _));
        Assert.Equal(-1, PacketParser.TotalLength(new byte[3]));
    }
}
