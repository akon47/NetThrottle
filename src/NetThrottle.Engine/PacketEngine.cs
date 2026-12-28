using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using NetThrottle.Core.Models;
using NetThrottle.Core.RateLimiting;
using NetThrottle.Engine.Native;

namespace NetThrottle.Engine;

/// <summary>
/// The traffic-shaping core. It runs in one of two modes:
///
/// * <b>Sniff</b> (no active limits): a copy of each TCP/UDP packet is read for
///   live statistics, but packets are NOT diverted or re-injected — so there is
///   essentially no impact on throughput.
/// * <b>Divert</b> (at least one limit): packets are intercepted at the network
///   layer, attributed to a process, and released through a per-(process,
///   direction) <see cref="TokenBucket"/>: packets are delayed, in order, to honor
///   the configured average rate. Only when a sender keeps ignoring the limit is the
///   excess dropped, the way a router does it, so that the queue stays bounded.
///
/// WinDivert filters by port/IP (not by process), so a single handle carries all
/// TCP/UDP traffic; a pool of pump threads drains it in parallel (Recv/Send are
/// thread-safe) to spread the work across CPU cores while throttling. The mode
/// switches automatically as limits are added or cleared, so simply turning the
/// engine on with no limits does not slow the network down.
/// </summary>
public sealed class PacketEngine : IDisposable
{
    private const string Filter = "tcp or udp";

    private static readonly IEqualityComparer<(string Process, Direction Direction)> KeyCmp = new ProcessDirectionComparer();
    private static readonly int AddressSize = Marshal.SizeOf<WinDivertNative.Address>();

    private readonly object _gate = new();
    private readonly ProcessPortMap _portMap = new();
    private readonly ConcurrentDictionary<(string Process, Direction Direction), TokenBucket> _buckets = new(KeyCmp);
    private readonly ConcurrentDictionary<(string Process, Direction Direction), long> _traffic = new(KeyCmp);
    private readonly List<Thread> _pumps = new();
    private DelayedSender<QueuedPacket>? _delayed;

    private volatile IReadOnlyList<ThrottleRule> _rules = Array.Empty<ThrottleRule>();
    private nint _handle = WinDivertNative.InvalidHandle;
    private volatile bool _running;
    private bool _diverting;

    private readonly record struct QueuedPacket(byte[] Data, WinDivertNative.Address Address);

    /// <summary>Raised (on a worker thread) when the engine had to stop because of a native error.</summary>
    public event Action<Exception>? Faulted;

    public bool IsRunning => _running;

    /// <summary>Cumulative bytes seen per (process, direction). The UI samples this
    /// on a timer and differentiates it into a live rate.</summary>
    public IReadOnlyDictionary<(string Process, Direction Direction), long> SnapshotTraffic() =>
        new Dictionary<(string Process, Direction Direction), long>(_traffic, KeyCmp);

    /// <summary>Replace the active rule set. Safe to call while running; switches the
    /// capture mode between sniff and divert as limits appear or disappear.</summary>
    public void ApplyRules(IEnumerable<ThrottleRule> rules)
    {
        var list = rules.Where(r => r.Enabled).ToList();
        _rules = list;

        foreach (var rule in list)
        {
            UpsertBucket(rule.ProcessName, Direction.Inbound, rule.DownloadBytesPerSec);
            UpsertBucket(rule.ProcessName, Direction.Outbound, rule.UploadBytesPerSec);
        }

        lock (_gate)
        {
            if (_running && NeedDivert() != _diverting)
                ReopenPumpLocked(NeedDivert());
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_running) return;
            WinDivertNative.EnsureInitialized();
            OpenPumpLocked(NeedDivert());
            _running = true;
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (!_running) return;
            _running = false;
            ClosePumpLocked();
        }
    }

    private bool NeedDivert()
    {
        foreach (var rule in _rules)
            if (rule.DownloadBytesPerSec > 0 || rule.UploadBytesPerSec > 0)
                return true;
        return false;
    }

    private void ReopenPumpLocked(bool divert)
    {
        ClosePumpLocked();
        try
        {
            OpenPumpLocked(divert);
        }
        catch (Exception ex)
        {
            _running = false;
            ThreadPool.QueueUserWorkItem(_ => Faulted?.Invoke(ex));
        }
    }

    private void OpenPumpLocked(bool divert)
    {
        var flags = divert
            ? WinDivertNative.OpenFlags.None
            : WinDivertNative.OpenFlags.Sniff | WinDivertNative.OpenFlags.RecvOnly;

        nint handle = WinDivertNative.WinDivertOpen(Filter, WinDivertNative.Layer.Network, 0, flags);
        if (handle == WinDivertNative.InvalidHandle)
            throw new InvalidOperationException(
                "WinDivertOpen failed. Ensure WinDivert.dll/.sys are present and the app runs as administrator. " +
                $"Win32 error {Marshal.GetLastWin32Error()}.");

        if (divert)
        {
            // Bigger queues ride out bursts without dropping while shaping.
            WinDivertNative.WinDivertSetParam(handle, WinDivertNative.Param.QueueLength, 16384);
            WinDivertNative.WinDivertSetParam(handle, WinDivertNative.Param.QueueSize, 33554432);
            WinDivertNative.WinDivertSetParam(handle, WinDivertNative.Param.QueueTime, 2000);
        }

        _handle = handle;
        _diverting = divert;
        _delayed = divert ? new DelayedSender<QueuedPacket>(packet => Send(handle, packet), "NetThrottle.Delayed") : null;

        // One thread is plenty for sniffing; use a small pool to parallelize the
        // heavier divert path (parse + attribute + re-inject) across cores.
        int count = divert ? Math.Clamp(Environment.ProcessorCount - 1, 2, 8) : 1;
        for (int i = 0; i < count; i++)
        {
            var delayed = _delayed;
            var thread = new Thread(() => PumpLoop(handle, delayed))
            {
                IsBackground = true,
                Name = (divert ? "NetThrottle.Divert." : "NetThrottle.Sniff.") + i,
            };
            _pumps.Add(thread);
            thread.Start();
        }
    }

    /// <summary>
    /// Takes the engine off the network without losing a packet: no new packets are captured,
    /// the pumps finish the ones already captured, the delayed ones are sent, and only then is
    /// the handle closed.
    /// </summary>
    private void ClosePumpLocked()
    {
        if (_handle == WinDivertNative.InvalidHandle) return;

        WinDivertNative.WinDivertShutdown(_handle, WinDivertNative.ShutdownHow.Receive);
        foreach (var pump in _pumps)
            pump.Join(TimeSpan.FromSeconds(2));
        _pumps.Clear();

        _delayed?.Dispose();
        _delayed = null;

        WinDivertNative.WinDivertClose(_handle);
        _handle = WinDivertNative.InvalidHandle;
    }

    /// <summary>
    /// A pump died. While a diverting handle stays open without anybody reading it, the whole
    /// PC is offline, so the engine is taken down right away.
    /// </summary>
    private void Fail(nint handle, Exception ex) => ThreadPool.QueueUserWorkItem(_ =>
    {
        lock (_gate)
        {
            if (!_running || _handle != handle) return;
            _running = false;
            ClosePumpLocked();
        }
        Faulted?.Invoke(ex);
    });

    private void PumpLoop(nint handle, DelayedSender<QueuedPacket>? delayed)
    {
        bool divert = delayed is not null;
        const int bufferSize = 262144; // 256 KB holds many packets per syscall
        const int maxPackets = 255;    // WinDivert batch limit

        var buffer = new byte[bufferSize];
        var addrs = new WinDivertNative.Address[maxPackets];
        byte[]? sendBuffer = divert ? new byte[bufferSize] : null;
        var sendAddrs = divert ? new WinDivertNative.Address[maxPackets] : null;

        try
        {
            while (true)
            {
                uint addrLen = (uint)(addrs.Length * AddressSize);
                if (!WinDivertNative.WinDivertRecvEx(handle, buffer, (uint)buffer.Length, out uint recvLen,
                        0, addrs, ref addrLen, nint.Zero))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error is WinDivertNative.ERROR_NO_DATA or WinDivertNative.ERROR_INVALID_HANDLE or WinDivertNative.ERROR_OPERATION_ABORTED)
                        return; // shut down (mode switch / stop)
                    throw new InvalidOperationException($"Reading packets failed. Win32 error {error}.");
                }

                int count = (int)(addrLen / (uint)AddressSize);
                int offset = 0, sendBytes = 0, sendCount = 0;

                for (int i = 0; i < count && offset < recvLen; i++)
                {
                    int plen = PacketParser.TotalLength(buffer.AsSpan(offset, (int)recvLen - offset));
                    if (plen <= 0 || offset + plen > recvLen) break;

                    var bucket = Process(buffer.AsSpan(offset, plen), addrs[i], divert);

                    if (divert)
                    {
                        if (bucket is null)
                        {
                            // Re-inject immediately as part of one batched send.
                            Array.Copy(buffer, offset, sendBuffer!, sendBytes, plen);
                            sendAddrs![sendCount++] = addrs[i];
                            sendBytes += plen;
                        }
                        else if (bucket.TryReserve(plen, out TimeSpan delay))
                        {
                            // Every packet of a limited process takes this way, due or not,
                            // so that none overtakes one that is still waiting.
                            delayed!.Enqueue(new QueuedPacket(buffer.AsSpan(offset, plen).ToArray(), addrs[i]), delay);
                        }
                    }

                    offset += plen;
                }

                // Sniff mode only observes copies — the originals were never removed,
                // so nothing is sent back there.
                if (divert && sendCount > 0)
                    WinDivertNative.WinDivertSendEx(handle, sendBuffer!, (uint)sendBytes, out _,
                        0, sendAddrs!, (uint)(sendCount * AddressSize), nint.Zero);
            }
        }
        catch (Exception ex)
        {
            Fail(handle, ex);
        }
    }

    /// <summary>Counts the packet and returns the bucket it has to pass, or null when it is not limited.</summary>
    private TokenBucket? Process(ReadOnlySpan<byte> packet, WinDivertNative.Address addr, bool divert)
    {
        if (!PacketParser.TryParse(packet, out var info))
            return null;

        var direction = addr.IsOutbound ? Direction.Outbound : Direction.Inbound;
        ushort localPort = addr.IsOutbound ? info.SrcPort : info.DstPort;
        string? process = _portMap.ResolveProcessName(info.Protocol, info.IsIPv6, localPort);
        if (process is not { Length: > 0 })
            return null;

        var key = (process, direction);
        long len = packet.Length;
        _traffic.AddOrUpdate(key, static (_, l) => l, static (_, v, l) => v + l, len);

        if (divert &&
            FindRule(process, info.Protocol) is { } rule &&
            rule.LimitsDirection(direction) &&
            _buckets.TryGetValue(key, out var bucket))
            return bucket;

        return null;
    }

    private ThrottleRule? FindRule(string process, ProtocolKind protocol)
    {
        foreach (var rule in _rules)
        {
            if (!rule.ProcessName.Equals(process, StringComparison.OrdinalIgnoreCase)) continue;
            if (!rule.Protocol.HasFlag(protocol)) continue;
            return rule;
        }
        return null;
    }

    private static void Send(nint handle, QueuedPacket packet)
    {
        var address = packet.Address;
        WinDivertNative.WinDivertSend(handle, packet.Data, (uint)packet.Data.Length, out _, ref address);
    }

    private void UpsertBucket(string process, Direction direction, long ratePerSec)
    {
        if (string.IsNullOrWhiteSpace(process) || ratePerSec <= 0) return;
        _buckets.AddOrUpdate((process, direction),
            _ => new TokenBucket(ratePerSec),
            (_, existing) => { existing.UpdateRate(ratePerSec); return existing; });
    }

    /// <summary>Case-insensitive on the process name; allocation-free (no per-packet key string).</summary>
    private sealed class ProcessDirectionComparer : IEqualityComparer<(string Process, Direction Direction)>
    {
        public bool Equals((string Process, Direction Direction) x, (string Process, Direction Direction) y)
            => x.Direction == y.Direction && string.Equals(x.Process, y.Process, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Process, Direction Direction) k)
            => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(k.Process), (int)k.Direction);
    }

    public void Dispose() => Stop();
}
