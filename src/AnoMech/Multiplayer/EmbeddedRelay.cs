using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using AnoMech.Core;
using AnoMech.Relay;

namespace AnoMech.Multiplayer;

public enum RadminStatusKind
{
    Ready,
    NotRunning,
    Offline,
}

public sealed record RadminStatus(
    RadminStatusKind Kind,
    string? Ip,
    string? BroadcastIp,
    bool ServiceRunning,
    bool AdapterUp,
    bool TunnelConnected);

public sealed record LocalNetworkAddress(
    string Ip,
    string InterfaceName,
    string Description,
    bool IsRadmin,
    bool IsVirtualLan)
{
    public string DisplayLabel =>
        IsRadmin ? $"蓝灯 (Radmin VPN) · {Ip}"
        : IsVirtualLan ? $"虚拟局域网 ({InterfaceName}) · {Ip}"
        : $"局域网 ({InterfaceName}) · {Ip}";
}

// A relay run inside the plugin, owned by the host: started by hosting a local room and stopped
// when the host leaves the session or unloads the plugin.
public sealed class EmbeddedRelay : IDisposable
{
    public const string DirectSessionCode = "UMAD22";

    private const int AfInet = 2;
    private const int AfInet6 = 23;
    private const int TcpTableOwnerPidConnections = 4;
    private const uint MibTcpStateEstab = 5;
    private const uint ErrorInsufficientBuffer = 122;

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(
        IntPtr pTcpTable,
        ref int pdwSize,
        bool bOrder,
        int ulAf,
        int tableClass,
        uint reserved);

    private RelayServer? server;
    private RelayServer? drainingServer;

    public bool IsRunning { get; private set; }
    public int Port { get; private set; }

    public string LocalUrl => $"ws://127.0.0.1:{Port}";

    // Null on success, otherwise why the server couldn't start.
    public string? Start(int preferredPort)
    {
        if (IsRunning) return null;

        if (drainingServer is { } old)
        {
            drainingServer = null;
            StopServer(old);
        }

        RelayServer? started = null;
        SocketError? socketError = null;
        Exception? fatalError = null;

        if (preferredPort is >= 1 and <= 65535)
        {
            TryStartRelay(preferredPort, out started, out socketError, out fatalError);
            if (started == null && socketError is SocketError.AddressAlreadyInUse or SocketError.AccessDenied)
            {
                DiagnosticLog.Warn(
                    $"[EmbeddedRelay] Preferred port {preferredPort} unavailable ({socketError}); falling back to OS-assigned port.");
                TryStartRelay(0, out started, out _, out fatalError);
            }
        }
        else
        {
            TryStartRelay(0, out started, out _, out fatalError);
        }

        if (started == null)
            return $"无法启动本地中继服务：{fatalError?.Message ?? "未知错误"}";

        server = started;
        Port = started.LocalEndPoint?.Port ?? (preferredPort is >= 1 and <= 65535 ? preferredPort : 0);
        IsRunning = true;
        DiagnosticLog.Info($"[EmbeddedRelay] Listening on port {Port}.");
        return null;
    }

    private static void TryStartRelay(
        int port,
        out RelayServer? started,
        out SocketError? socketError,
        out Exception? fatalError)
    {
        var options = new RelayOptions
        {
            BindAddress = IPAddress.IPv6Any,
            Port = port,
            FixedSessionCode = DirectSessionCode,
            AccessToken = null,
            AdminToken = null,
            RequireTls = false,
        };

        var candidate = new RelayServer(options, new DiagnosticRelayLog());
        try
        {
            candidate.Start();
            started = candidate;
            socketError = null;
            fatalError = null;
        }
        catch (SocketException ex)
        {
            StopServer(candidate);
            started = null;
            socketError = ex.SocketErrorCode;
            fatalError = ex;
        }
        catch (Exception ex)
        {
            StopServer(candidate);
            started = null;
            socketError = null;
            fatalError = ex;
        }
    }

    public RelayServer? DetachServer()
    {
        var active = server;
        server = null;
        IsRunning = false;
        if (active != null)
            drainingServer = active;
        return active;
    }

    public void StopDetachedServer(RelayServer? target)
    {
        if (target == null) return;
        if (ReferenceEquals(drainingServer, target))
            drainingServer = null;
        StopServer(target);
    }

    public void Stop()
    {
        var active = server;
        server = null;
        var draining = drainingServer;
        drainingServer = null;
        IsRunning = false;
        if (active != null) StopServer(active);
        if (draining != null && !ReferenceEquals(draining, active)) StopServer(draining);
    }

    private static void StopServer(RelayServer target)
    {
        var stopTask = target.DisposeAsync().AsTask();
        _ = stopTask.ContinueWith(
            t =>
            {
                if (t.Exception is { } ex)
                    DiagnosticLog.Warn($"[EmbeddedRelay] Shutdown error: {ex.GetBaseException().Message}");
            },
            System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted);
    }

    public void Dispose() => Stop();

    private const long RadminCacheIntervalMs = 2000;
    private static RadminStatus cachedRadminStatus = new(RadminStatusKind.NotRunning, null, null, false, false, false);
    private static long lastRadminScanTickMs;
    private static RadminStatusKind? lastLoggedRadminKind;
    private static string? lastLoggedRadminIp;

    public static RadminStatus GetCachedRadminStatus(bool force = false)
    {
        var now = Environment.TickCount64;
        if (!force && lastRadminScanTickMs != 0 && now - lastRadminScanTickMs < RadminCacheIntervalMs)
            return cachedRadminStatus;

        lastRadminScanTickMs = now;
        cachedRadminStatus = DetectRadminStatus();

        if (lastLoggedRadminKind != cachedRadminStatus.Kind
            || !string.Equals(lastLoggedRadminIp, cachedRadminStatus.Ip, StringComparison.Ordinal))
        {
            lastLoggedRadminKind = cachedRadminStatus.Kind;
            lastLoggedRadminIp = cachedRadminStatus.Ip;
            DiagnosticLog.Info(
                $"[EmbeddedRelay] Radmin status: {cachedRadminStatus.Kind}, ip={cachedRadminStatus.Ip ?? "none"}, " +
                $"svc={cachedRadminStatus.ServiceRunning}, adapter={cachedRadminStatus.AdapterUp}, tunnel={cachedRadminStatus.TunnelConnected}.");
        }

        return cachedRadminStatus;
    }

    internal static bool IsRadminHostUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url.Contains("://", StringComparison.Ordinal) ? url : $"ws://{url}", UriKind.Absolute, out var uri))
            return false;
        if (!IPAddress.TryParse(uri.Host, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
            return false;
        return ip.GetAddressBytes()[0] == 26;
    }

    public static RadminStatus DetectRadminStatus()
    {
        var svcPids = GetProcessIds("RvControlSvc");
        var svcRunning = svcPids.Count > 0;

        var adapterUp = false;
        string? radminIp = null;
        string? broadcastIp = null;

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                var name = ni.Name ?? string.Empty;
                var desc = ni.Description ?? string.Empty;
                var nameMatchesRadmin = name.Contains("Radmin", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("Radmin", StringComparison.OrdinalIgnoreCase);

                IPInterfaceProperties ipProps;
                try { ipProps = ni.GetIPProperties(); }
                catch { continue; }

                foreach (var uni in ipProps.UnicastAddresses)
                {
                    var addr = uni.Address;
                    if (addr.AddressFamily != AddressFamily.InterNetwork) continue;
                    var bytes = addr.GetAddressBytes();
                    if (bytes.Length != 4) continue;
                    if (bytes[0] == 127 || (bytes[0] == 169 && bytes[1] == 254)) continue;

                    if (nameMatchesRadmin || bytes[0] == 26)
                    {
                        adapterUp = true;
                        radminIp = addr.ToString();
                        broadcastIp = ComputeDirectedBroadcast(bytes, uni.IPv4Mask).ToString();
                        break;
                    }
                }

                if (adapterUp) break;
            }
        }
        catch (Exception e)
        {
            DiagnosticLog.Warn($"[EmbeddedRelay] Radmin adapter inspection failed: {e.Message}");
        }

        if (!svcRunning)
            return new RadminStatus(RadminStatusKind.NotRunning, null, null, false, adapterUp, false);

        var tunnelConnected = HasEstablishedNonLoopbackTcp(svcPids);
        if (!adapterUp || radminIp == null || !tunnelConnected)
            return new RadminStatus(RadminStatusKind.Offline, null, null, true, adapterUp, tunnelConnected);

        return new RadminStatus(RadminStatusKind.Ready, radminIp, broadcastIp, true, true, true);
    }

    public static IReadOnlyList<LocalNetworkAddress> DiscoverLocalAddresses()
    {
        var radminReady = DetectRadminStatus().Kind == RadminStatusKind.Ready;
        var results = new List<LocalNetworkAddress>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                var name = ni.Name ?? string.Empty;
                var desc = ni.Description ?? string.Empty;
                IPInterfaceProperties ipProps;
                try { ipProps = ni.GetIPProperties(); }
                catch { continue; }

                foreach (var uni in ipProps.UnicastAddresses)
                {
                    var addr = uni.Address;
                    if (addr.AddressFamily != AddressFamily.InterNetwork) continue;
                    var bytes = addr.GetAddressBytes();
                    if (bytes.Length != 4) continue;

                    // Skip loopback (127.x), APIPA (169.254.x), and proxy Fake-IP TUN (198.18.0.0/15).
                    if (bytes[0] == 127) continue;
                    if (bytes[0] == 169 && bytes[1] == 254) continue;
                    if (bytes[0] == 198 && (bytes[1] == 18 || bytes[1] == 19)) continue;

                    var isRadmin = name.Contains("Radmin", StringComparison.OrdinalIgnoreCase)
                        || desc.Contains("Radmin", StringComparison.OrdinalIgnoreCase)
                        || bytes[0] == 26;

                    if (isRadmin && !radminReady) continue;

                    var ip = addr.ToString();
                    if (!seen.Add(ip)) continue;

                    var isVirtualLan = !isRadmin && (IsVirtualAdapterText(name) || IsVirtualAdapterText(desc)
                        || (bytes[0] == 100 && bytes[1] is >= 64 and <= 127)
                        || bytes[0] == 25);

                    results.Add(new LocalNetworkAddress(ip, name, desc, isRadmin, isVirtualLan));
                }
            }
        }
        catch (Exception e)
        {
            DiagnosticLog.Warn($"[EmbeddedRelay] Failed to enumerate local addresses: {e.Message}");
            return [];
        }

        results.Sort((a, b) =>
        {
            var rankA = a.IsRadmin ? 0 : a.IsVirtualLan ? 1 : 2;
            var rankB = b.IsRadmin ? 0 : b.IsVirtualLan ? 1 : 2;
            var cmp = rankA.CompareTo(rankB);
            return cmp != 0 ? cmp : string.CompareOrdinal(a.Ip, b.Ip);
        });

        return results;
    }

    public static IReadOnlyList<(IPAddress LocalIp, IPAddress BroadcastIp)> GetBroadcastTargets()
    {
        var radminReady = DetectRadminStatus().Kind == RadminStatusKind.Ready;
        var targets = new List<(IPAddress LocalIp, IPAddress BroadcastIp, int Rank)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                var name = ni.Name ?? string.Empty;
                var desc = ni.Description ?? string.Empty;
                IPInterfaceProperties ipProps;
                try { ipProps = ni.GetIPProperties(); }
                catch { continue; }

                foreach (var uni in ipProps.UnicastAddresses)
                {
                    var addr = uni.Address;
                    if (addr.AddressFamily != AddressFamily.InterNetwork) continue;
                    var bytes = addr.GetAddressBytes();
                    if (bytes.Length != 4) continue;

                    if (bytes[0] == 127) continue;
                    if (bytes[0] == 169 && bytes[1] == 254) continue;
                    if (bytes[0] == 198 && (bytes[1] == 18 || bytes[1] == 19)) continue;

                    var isRadmin = name.Contains("Radmin", StringComparison.OrdinalIgnoreCase)
                        || desc.Contains("Radmin", StringComparison.OrdinalIgnoreCase)
                        || bytes[0] == 26;

                    if (isRadmin && !radminReady) continue;

                    var ipKey = addr.ToString();
                    if (!seen.Add(ipKey)) continue;

                    var broadcast = ComputeDirectedBroadcast(bytes, uni.IPv4Mask);
                    var rank = isRadmin ? 0 : 1;
                    targets.Add((addr, broadcast, rank));
                }
            }
        }
        catch (Exception e)
        {
            DiagnosticLog.Warn($"[EmbeddedRelay] Failed to enumerate broadcast targets: {e.Message}");
        }

        targets.Sort((a, b) => a.Rank.CompareTo(b.Rank));
        var list = new List<(IPAddress LocalIp, IPAddress BroadcastIp)>(targets.Count);
        foreach (var t in targets)
            list.Add((t.LocalIp, t.BroadcastIp));
        return list;
    }

    private static HashSet<int> GetProcessIds(string processName)
    {
        var pids = new HashSet<int>();
        Process[] procs = [];
        try
        {
            procs = Process.GetProcessesByName(processName);
            foreach (var p in procs)
                pids.Add(p.Id);
        }
        catch
        {
            // ignore
        }
        finally
        {
            foreach (var p in procs)
                p.Dispose();
        }
        return pids;
    }

    private static bool HasEstablishedNonLoopbackTcp(HashSet<int> pids)
    {
        if (pids.Count == 0) return false;
        try
        {
            return HasEstablishedTcpForFamily(pids, AfInet)
                || HasEstablishedTcpForFamily(pids, AfInet6);
        }
        catch (Exception e)
        {
            DiagnosticLog.Warn($"[EmbeddedRelay] TCP table inspection failed: {e.Message}");
            return false;
        }
    }

    private static bool HasEstablishedTcpForFamily(HashSet<int> pids, int addressFamily)
    {
        var size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, addressFamily, TcpTableOwnerPidConnections, 0);
        if (size <= 0) return false;

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                var ret = GetExtendedTcpTable(buffer, ref size, false, addressFamily, TcpTableOwnerPidConnections, 0);
                if (ret == ErrorInsufficientBuffer)
                    continue;
                if (ret != 0)
                    return false;

                var count = Marshal.ReadInt32(buffer);
                var row = buffer + 4;
                if (addressFamily == AfInet)
                {
                    for (var i = 0; i < count; i++)
                    {
                        var state = (uint)Marshal.ReadInt32(row, 0);
                        var remoteAddr = (uint)Marshal.ReadInt32(row, 12);
                        var pid = Marshal.ReadInt32(row, 20);
                        if (state == MibTcpStateEstab
                            && pids.Contains(pid)
                            && remoteAddr != 0
                            && (remoteAddr & 0xFF) != 127)
                            return true;
                        row += 24;
                    }
                }
                else
                {
                    var remoteBytes = new byte[16];
                    for (var i = 0; i < count; i++)
                    {
                        Marshal.Copy(row + 24, remoteBytes, 0, 16);
                        var state = (uint)Marshal.ReadInt32(row, 48);
                        var pid = Marshal.ReadInt32(row, 52);
                        if (state == MibTcpStateEstab
                            && pids.Contains(pid)
                            && !IsZeroOrLoopbackIpv6(remoteBytes))
                            return true;
                        row += 56;
                    }
                }

                return false;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        return false;
    }

    private static bool IsZeroOrLoopbackIpv6(byte[] addr)
    {
        var anyNonZero = false;
        for (var i = 0; i < 15; i++)
        {
            if (addr[i] != 0) anyNonZero = true;
        }
        if (!anyNonZero && (addr[15] == 0 || addr[15] == 1))
            return true;

        // Check IPv4-mapped ::ffff:127.x.x.x or ::ffff:0.0.0.0
        var isMapped = true;
        for (var i = 0; i < 10; i++)
        {
            if (addr[i] != 0) { isMapped = false; break; }
        }
        if (isMapped && addr[10] == 0xFF && addr[11] == 0xFF)
            return addr[12] == 127 || (addr[12] == 0 && addr[13] == 0 && addr[14] == 0 && addr[15] == 0);

        return false;
    }

    private static IPAddress ComputeDirectedBroadcast(byte[] ipBytes, IPAddress? mask)
    {
        var maskBytes = mask is { AddressFamily: AddressFamily.InterNetwork } m ? m.GetAddressBytes() : null;
        if (maskBytes is not { Length: 4 })
            return IPAddress.Broadcast;

        var result = new byte[4];
        for (var i = 0; i < 4; i++)
            result[i] = (byte)((ipBytes[i] & maskBytes[i]) | (~maskBytes[i] & 0xFF));
        return new IPAddress(result);
    }

    private static bool IsVirtualAdapterText(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        return text.Contains("ZeroTier", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)
            || text.Contains("WireGuard", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Hamachi", StringComparison.OrdinalIgnoreCase)
            || text.Contains("EasyTier", StringComparison.OrdinalIgnoreCase)
            || text.Contains("OpenVPN", StringComparison.OrdinalIgnoreCase)
            || text.Contains("TAP", StringComparison.OrdinalIgnoreCase)
            || text.Contains("TUN", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class DiagnosticRelayLog : IRelayLog
    {
        public void Info(string message) => DiagnosticLog.Info(message);
        public void Warn(string message) => DiagnosticLog.Warn(message);
        public void Detail(string message) => DiagnosticLog.Debug(message);
    }
}
