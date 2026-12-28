using System.Runtime.InteropServices;

namespace NetThrottle.Engine.Native;

/// <summary>
/// Minimal IP Helper (iphlpapi.dll) bindings used to map a local port to the
/// owning process id via the extended TCP/UDP tables.
/// </summary>
internal static class IpHelperNative
{
    private const string Dll = "iphlpapi.dll";

    public const int AF_INET = 2;
    public const int AF_INET6 = 23;

    public const int TCP_TABLE_OWNER_PID_ALL = 5;
    public const int UDP_TABLE_OWNER_PID = 1;

    public const uint ERROR_INSUFFICIENT_BUFFER = 122;

    /// <summary>Where a MIB_*ROW_OWNER_PID keeps its local port (network byte order) and process id.</summary>
    public readonly record struct RowLayout(int Size, int PortOffset, int PidOffset);

    // State, LocalAddr, LocalPort, RemoteAddr, RemotePort, OwningPid
    public static readonly RowLayout Tcp4Row = new(24, 8, 20);

    // LocalAddr[16], LocalScopeId, LocalPort, RemoteAddr[16], RemoteScopeId, RemotePort, State, OwningPid
    public static readonly RowLayout Tcp6Row = new(56, 20, 52);

    // LocalAddr, LocalPort, OwningPid
    public static readonly RowLayout Udp4Row = new(12, 4, 8);

    // LocalAddr[16], LocalScopeId, LocalPort, OwningPid
    public static readonly RowLayout Udp6Row = new(28, 20, 24);

    public delegate uint GetTable(
        nint table, ref int size, bool sort, int ipVersion, int tableClass, uint reserved);

    [DllImport(Dll)]
    public static extern uint GetExtendedTcpTable(
        nint table, ref int size, bool sort, int ipVersion, int tableClass, uint reserved);

    [DllImport(Dll)]
    public static extern uint GetExtendedUdpTable(
        nint table, ref int size, bool sort, int ipVersion, int tableClass, uint reserved);
}
