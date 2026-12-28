using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using NetThrottle.Core.Models;
using NetThrottle.Engine.Native;

namespace NetThrottle.Engine;

/// <summary>
/// Resolves a (protocol, IP version, local port) triple to the owning process name by
/// periodically snapshotting the extended TCP/UDP tables. The snapshot is cheap relative
/// to the packet rate, so we refresh on a short interval and let the packet pumps read
/// immutable dictionaries.
/// </summary>
public sealed class ProcessPortMap
{
    private readonly TimeSpan _refreshInterval;
    private readonly ConcurrentDictionary<int, string> _pidToName = new();
    private volatile Snapshot _ports = new([], [], [], []);
    private long _lastRefreshTicks;
    private int _refreshing;

    private sealed record Snapshot(
        Dictionary<ushort, int> Tcp4, Dictionary<ushort, int> Tcp6,
        Dictionary<ushort, int> Udp4, Dictionary<ushort, int> Udp6);

    public ProcessPortMap(TimeSpan? refreshInterval = null)
    {
        _refreshInterval = refreshInterval ?? TimeSpan.FromMilliseconds(250);
        Refresh();
    }

    /// <summary>Process image name (e.g. "chrome.exe") owning the local port, or null.</summary>
    public string? ResolveProcessName(ProtocolKind protocol, bool ipv6, ushort localPort)
    {
        MaybeRefresh();
        var ports = _ports;
        var (v4, v6) = protocol == ProtocolKind.Udp ? (ports.Udp4, ports.Udp6) : (ports.Tcp4, ports.Tcp6);

        // A dual-stack socket carries IPv4 traffic but is only listed as IPv6, so the
        // other table is the fallback.
        var (own, other) = ipv6 ? (v6, v4) : (v4, v6);
        if (!own.TryGetValue(localPort, out int pid) && !other.TryGetValue(localPort, out pid)) return null;
        return ResolveName(pid);
    }

    private void MaybeRefresh()
    {
        if (Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastRefreshTicks)) >= _refreshInterval)
            Refresh();
    }

    private void Refresh()
    {
        // Several pumps ask at once; one refresh is enough, the others keep the old snapshot.
        if (Interlocked.Exchange(ref _refreshing, 1) != 0) return;
        try
        {
            var old = _ports;
            var ports = new Snapshot(
                Read(IpHelperNative.GetExtendedTcpTable, IpHelperNative.AF_INET, IpHelperNative.TCP_TABLE_OWNER_PID_ALL, IpHelperNative.Tcp4Row) ?? old.Tcp4,
                Read(IpHelperNative.GetExtendedTcpTable, IpHelperNative.AF_INET6, IpHelperNative.TCP_TABLE_OWNER_PID_ALL, IpHelperNative.Tcp6Row) ?? old.Tcp6,
                Read(IpHelperNative.GetExtendedUdpTable, IpHelperNative.AF_INET, IpHelperNative.UDP_TABLE_OWNER_PID, IpHelperNative.Udp4Row) ?? old.Udp4,
                Read(IpHelperNative.GetExtendedUdpTable, IpHelperNative.AF_INET6, IpHelperNative.UDP_TABLE_OWNER_PID, IpHelperNative.Udp6Row) ?? old.Udp6);

            // Windows reuses process ids: forget the name as soon as the id owns no port.
            var alive = new HashSet<int>(ports.Tcp4.Values);
            alive.UnionWith(ports.Tcp6.Values);
            alive.UnionWith(ports.Udp4.Values);
            alive.UnionWith(ports.Udp6.Values);
            foreach (int pid in _pidToName.Keys)
                if (!alive.Contains(pid))
                    _pidToName.TryRemove(pid, out _);

            _ports = ports;
        }
        finally
        {
            Interlocked.Exchange(ref _lastRefreshTicks, Stopwatch.GetTimestamp());
            Volatile.Write(ref _refreshing, 0);
        }
    }

    /// <summary>Reads one table as local port → process id, or null when it cannot be read.</summary>
    private static Dictionary<ushort, int>? Read(
        IpHelperNative.GetTable getTable, int family, int tableClass, IpHelperNative.RowLayout row)
    {
        int size = 0;
        getTable(nint.Zero, ref size, false, family, tableClass, 0);

        // The table can grow between asking for its size and reading it.
        for (int attempt = 0; attempt < 5; attempt++)
        {
            size += 4096;
            nint buffer = Marshal.AllocHGlobal(size);
            try
            {
                uint error = getTable(buffer, ref size, false, family, tableClass, 0);
                if (error == IpHelperNative.ERROR_INSUFFICIENT_BUFFER) continue;
                if (error != 0) return null;

                int count = Marshal.ReadInt32(buffer);
                var result = new Dictionary<ushort, int>(count);
                for (int i = 0; i < count; i++)
                {
                    nint entry = buffer + 4 + i * row.Size;
                    int pid = Marshal.ReadInt32(entry + row.PidOffset);
                    // A closed connection in TIME_WAIT belongs to nobody (process 0) and must
                    // not hide a live socket on the same port.
                    if (pid != 0)
                        result[BinaryPrimitives.ReverseEndianness((ushort)Marshal.ReadInt16(entry + row.PortOffset))] = pid;
                }
                return result;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        return null;
    }

    private string ResolveName(int pid) => _pidToName.GetOrAdd(pid, static id =>
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return process.ProcessName + ".exe";
        }
        catch
        {
            return string.Empty;
        }
    });
}
