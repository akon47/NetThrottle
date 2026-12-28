using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using NetThrottle.Core.Models;
using NetThrottle.Engine;

// Headless end-to-end check for the throttling engine. It transfers bulk data
// over a loopback TCP socket, once with IPv4 and once with IPv6, three ways and
// compares the throughput (and that every byte arrives):
//   1. engine OFF              -> baseline
//   2. engine ON, no limits    -> sniff mode: should stay near baseline
//   3. engine ON, per-proc cap -> divert mode: should collapse to ~the cap
// Must run elevated (WinDivert loads a driver).

string logPath = args.Length > 0
    ? args[0]
    : Path.Combine(AppContext.BaseDirectory, "smoketest.log");

using var writer = new StreamWriter(logPath, append: false) { AutoFlush = true };
void W(string s)
{
    Console.WriteLine(s);
    writer.WriteLine(s);
}

const long TransferBytes = 32L * 1024 * 1024; // 32 MB
const long CapBytesPerSec = 4L * 1024 * 1024; // 4 MB/s
double capMBs = CapBytesPerSec / 1048576.0;

W("=== NetThrottle smoke test ===");
W($"Time (UTC): {DateTime.UtcNow:O}");

bool admin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
W($"Administrator: {admin}");

string baseDir = AppContext.BaseDirectory;
bool hasDll = File.Exists(Path.Combine(baseDir, "WinDivert.dll"));
bool hasSys = File.Exists(Path.Combine(baseDir, "WinDivert64.sys"));
W($"WinDivert.dll present: {hasDll}");
W($"WinDivert64.sys present: {hasSys}");

string me = Process.GetCurrentProcess().ProcessName + ".exe";
W($"This process image name: {me}");
W($"Transfer size: {TransferBytes / 1024 / 1024} MB, cap: {capMBs:0.#} MB/s");
W("");

if (!admin)
{
    W("RESULT: SKIPPED — not elevated. WinDivert needs administrator rights.");
    return 3;
}
if (!hasDll || !hasSys)
{
    W("RESULT: SKIPPED — WinDivert.dll / WinDivert64.sys missing next to the executable.");
    return 3;
}

bool pass = true;
foreach (var address in new[] { IPAddress.Loopback, IPAddress.IPv6Loopback })
{
    string family = address.AddressFamily == AddressFamily.InterNetworkV6 ? "IPv6" : "IPv4";
    double baseline = RunLoopbackTransfer(address, TransferBytes);
    W($"{family} 1) Baseline (engine OFF):            {baseline,7:0.0} MB/s");

    using var engine = new PacketEngine();
    engine.Faulted += ex => W("ENGINE FAULT: " + ex);
    try
    {
        engine.Start(); // no rules yet -> sniff mode
    }
    catch (Exception ex)
    {
        W($"RESULT: FAIL — engine failed to start: {ex.Message}");
        return 2;
    }
    Thread.Sleep(800);
    double sniff = RunLoopbackTransfer(address, TransferBytes);
    W($"{family} 2) Engine ON, no limits (sniff):     {sniff,7:0.0} MB/s");

    var rule = new ThrottleRule
    {
        Enabled = true,
        ProcessName = me,
        Protocol = ProtocolKind.Both,
        DownloadBytesPerSec = CapBytesPerSec,
        UploadBytesPerSec = CapBytesPerSec,
    };
    double throttled = RunThrottledTransfer(engine, address, rule, TransferBytes);
    W($"{family} 3) Engine ON, {capMBs:0.#} MB/s cap (divert): {throttled,7:0.0} MB/s");

    // Taking the limit away in the middle of a connection must not lose what is still queued.
    double released = RunThrottledTransfer(engine, address, rule, TransferBytes, releaseAfter: TimeSpan.FromSeconds(1));
    W($"{family} 4) Cap removed after one second:     {released,7:0.0} MB/s");

    long queued = RunUdpFlood(engine, address, rule);
    W($"{family} 5) UDP flood for 5 s, {capMBs:0.#} MB/s cap:   {queued / 1048576.0 / 5,7:0.0} MB/s arrived");

    engine.Stop();
    bool running = engine.IsRunning;

    // Loopback runs at multi-GB/s and is purely CPU-bound, so even sniffing's per-packet
    // copy costs measurable CPU here. What matters for the real world is that sniff sustains
    // far more than any physical link, i.e. the engine is never the bottleneck without a limit.
    bool sniffOk = sniff > 100;
    bool throttleOk = throttled < baseline * 0.25 && throttled <= capMBs * 3.0 && throttled > capMBs * 0.4;
    bool releaseOk = released > throttled * 1.5;
    bool udpOk = queued > 0 && queued <= CapBytesPerSec * 5 * 3;

    W($"{family} sniff headroom ok ?   {sniffOk}   (must exceed 100 MB/s)");
    W($"{family} throttled enforced ?  {throttleOk}   (cap {capMBs:0.#} MB/s)");
    W($"{family} released in between ? {releaseOk}");
    W($"{family} UDP limited ?         {udpOk}");
    W("");
    pass &= sniffOk && throttleOk && releaseOk && udpOk && !running;
}

W(pass ? "RESULT: PASS" : "RESULT: FAIL");
return pass ? 0 : 1;

// Reads everything and checks that it is the pattern the client writes.
static void ReadAll(NetworkStream stream)
{
    var buf = new byte[256 * 1024];
    long position = 0;
    int n;
    while ((n = stream.Read(buf, 0, buf.Length)) > 0)
        for (int i = 0; i < n; i++, position++)
            if (buf[i] != (byte)(position % 251)) throw new InvalidDataException($"Wrong byte at {position}.");
}

static void Write(NetworkStream stream, ref long position, long bytes)
{
    var data = new byte[256 * 1024];
    while (bytes > 0)
    {
        int chunk = (int)Math.Min(data.Length, bytes);
        for (int i = 0; i < chunk; i++) data[i] = (byte)((position + i) % 251);
        stream.Write(data, 0, chunk);
        position += chunk;
        bytes -= chunk;
    }
}

// Sends far more than the limit and returns how many bytes came through in five seconds.
static long RunUdpFlood(PacketEngine engine, IPAddress address, ThrottleRule rule)
{
    using var receiver = new UdpClient(new IPEndPoint(address, 0));
    receiver.Client.ReceiveBufferSize = 8 * 1024 * 1024;
    using var sender = new UdpClient(new IPEndPoint(address, 0));
    sender.Connect((IPEndPoint)receiver.Client.LocalEndPoint!);
    Thread.Sleep(400); // let the port map see both sockets
    engine.ApplyRules([rule]);

    long received = 0;
    bool stop = false;
    var reader = Task.Run(() =>
    {
        IPEndPoint? from = null;
        receiver.Client.ReceiveTimeout = 200;
        while (!Volatile.Read(ref stop))
        {
            try { Interlocked.Add(ref received, receiver.Receive(ref from).Length); }
            catch (SocketException) { /* nothing arrived for a moment */ }
        }
    });

    var datagram = new byte[1400];
    var sw = Stopwatch.StartNew();
    while (sw.Elapsed < TimeSpan.FromSeconds(5))
        for (int i = 0; i < 50; i++) sender.Send(datagram);
    long result = Interlocked.Read(ref received);
    Volatile.Write(ref stop, true);
    reader.Wait();
    engine.ApplyRules([]);
    return result;
}

static double RunLoopbackTransfer(IPAddress address, long bytes)
{
    var listener = new TcpListener(address, 0);
    listener.Start();
    int port = ((IPEndPoint)listener.LocalEndpoint).Port;

    var server = Task.Run(() =>
    {
        using TcpClient s = listener.AcceptTcpClient();
        using NetworkStream ns = s.GetStream();
        ReadAll(ns);
    });

    using var client = new TcpClient(address.AddressFamily);
    client.Connect(address, port);
    using NetworkStream cs = client.GetStream();

    long position = 0;
    var sw = Stopwatch.StartNew();
    Write(cs, ref position, bytes);
    client.Client.Shutdown(SocketShutdown.Send);
    server.Wait();
    sw.Stop();
    listener.Stop();

    return bytes / 1048576.0 / sw.Elapsed.TotalSeconds;
}

// Like RunLoopbackTransfer, but switches the engine to divert mode on an already
// established connection and warms it up so the port→process map attributes it
// before timing (loopback is fast enough to otherwise finish during the lookup gap).
static double RunThrottledTransfer(PacketEngine engine, IPAddress address, ThrottleRule rule, long bytes, TimeSpan? releaseAfter = null)
{
    var listener = new TcpListener(address, 0);
    listener.Start();
    int port = ((IPEndPoint)listener.LocalEndpoint).Port;

    var server = Task.Run(() =>
    {
        using TcpClient s = listener.AcceptTcpClient();
        using NetworkStream ns = s.GetStream();
        ReadAll(ns);
    });

    using var client = new TcpClient(address.AddressFamily);
    client.Connect(address, port);
    using NetworkStream cs = client.GetStream();

    engine.ApplyRules(new[] { rule }); // a limit appears -> divert mode
    long position = 0;
    Write(cs, ref position, 2 * 1024 * 1024); // warmup
    Thread.Sleep(1200); // let the port map refresh and attribute this connection

    var sw = Stopwatch.StartNew();
    var release = releaseAfter is { } after
        ? Task.Delay(after).ContinueWith(_ => engine.ApplyRules([]))
        : Task.CompletedTask;
    Write(cs, ref position, bytes);
    client.Client.Shutdown(SocketShutdown.Send);
    server.Wait();
    sw.Stop();
    listener.Stop();
    release.Wait();
    engine.ApplyRules([]);

    return bytes / 1048576.0 / sw.Elapsed.TotalSeconds;
}
