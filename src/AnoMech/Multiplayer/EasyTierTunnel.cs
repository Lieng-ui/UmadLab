using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AnoMech.Core;

namespace AnoMech.Multiplayer;

public enum EasyTierTunnelState
{
    Idle,
    Starting,
    Connected,
    Failed,
}

// Manages the child easytier-core.exe process in --no-tun --use-smoltcp mode,
// binds it to a Windows Job Object (kill-on-close), and resolves healthy CN relay nodes.
public sealed class EasyTierTunnel : IDisposable
{
    private const string UptimeSummaryUrl = "https://info.qtet.cn/uptime/api/status-page/easytier";
    private const string UptimeHeartbeatUrl = "https://info.qtet.cn/uptime/api/status-page/heartbeat/easytier";
    private const string HostVirtualIp = "10.126.126.1";

    private static readonly TimeSpan UptimeQueryTimeout = TimeSpan.FromMilliseconds(2000);
    private const int LocalProbeTimeoutMs = 1000;
    private static readonly TimeSpan HostReadyWaitTimeout = TimeSpan.FromMilliseconds(4500);
    private static readonly TimeSpan PeerReadyWaitTimeout = TimeSpan.FromMilliseconds(10000);
    private static readonly TimeSpan PeerPostConnectDhcpGrace = TimeSpan.FromMilliseconds(6500);

    private static readonly string[] DefaultComplementaryFallback =
    {
        "wss://et.chinokou.cn",
        "tcp://183.230.36.171:11010",
        "tcp://225284.xyz:11010",
    };

    private static readonly Regex NodeUriRegex = new(
        @"(?:tcp|udp|ws|wss|wg|quic|faketcp)://[A-Za-z0-9.\-]+(?::\d{1,5})?(?:/[A-Za-z0-9._~\-/]*)?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly object gate = new();
    private RunningHandle? activeHandle;
    private volatile EasyTierTunnelState state = EasyTierTunnelState.Idle;
    private volatile string? roomCode;
    private volatile string? localForwardUrl;
    private volatile string? lastError;

    public EasyTierTunnelState State => state;
    public bool IsRunning => activeHandle != null && state is EasyTierTunnelState.Starting or EasyTierTunnelState.Connected;
    public string? RoomCode => roomCode;
    public string? LocalForwardUrl => localForwardUrl;
    public string? LastError => lastError;

    public async Task<EasyTierRoomCode> StartHostAsync(string binaryPath, int hostRelayPort, CancellationToken ct)
    {
        Stop();
        state = EasyTierTunnelState.Starting;
        lastError = null;

        var nodes = await ResolveRelayNodesAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        var code = EasyTierRoomCode.Create(hostRelayPort, nodes);
        var encoded = code.Encode();

        var startInfo = CreateBaseStartInfo(binaryPath);
        startInfo.ArgumentList.Add("-i");
        startInfo.ArgumentList.Add(HostVirtualIp);
        foreach (var node in code.PeerNodes)
        {
            startInfo.ArgumentList.Add("-p");
            startInfo.ArgumentList.Add(node);
        }
        startInfo.ArgumentList.Add("--network-name");
        startInfo.ArgumentList.Add(code.NetworkName);
        startInfo.ArgumentList.Add("--network-secret");
        startInfo.ArgumentList.Add(code.NetworkSecret);
        startInfo.ArgumentList.Add("--console-log-level");
        startInfo.ArgumentList.Add("info");

        DiagnosticLog.Info($"[EasyTier] Starting host tunnel for relay port {hostRelayPort} via {string.Join(", ", code.PeerNodes)}");

        var handle = LaunchProcess(startInfo);
        lock (gate)
        {
            activeHandle = handle;
        }

        try
        {
            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            waitCts.CancelAfter(HostReadyWaitTimeout);

            var readyTask = handle.PeerConnectedSource.Task;
            var exitTask = handle.ProcessExitSource.Task;
            var timeoutTask = Task.Delay(Timeout.Infinite, waitCts.Token);

            var completed = await Task.WhenAny(readyTask, exitTask, timeoutTask).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            if (completed == exitTask || handle.Process.HasExited)
            {
                var reason = FormatEarlyExitError("无法启动 EasyTier 房主通道", handle);
                throw new InvalidOperationException(reason);
            }

            if (completed == readyTask)
                DiagnosticLog.Info("[EasyTier] Host tunnel connected to public relay node.");
            else
                DiagnosticLog.Info("[EasyTier] Host tunnel running (continuing while relay link finishes connecting).");

            roomCode = encoded;
            localForwardUrl = null;
            state = EasyTierTunnelState.Connected;
            return code;
        }
        catch (OperationCanceledException)
        {
            Stop();
            throw;
        }
        catch (Exception ex)
        {
            lastError = ex.Message;
            Stop();
            state = EasyTierTunnelState.Failed;
            throw;
        }
    }

    public async Task<string> StartPeerAsync(string binaryPath, EasyTierRoomCode code, CancellationToken ct)
    {
        Stop();
        state = EasyTierTunnelState.Starting;
        lastError = null;

        var localForwardPort = AllocateFreeLoopbackPort();
        var forwardRule = $"tcp://127.0.0.1:{localForwardPort}/{HostVirtualIp}:{code.HostPort}";

        var startInfo = CreateBaseStartInfo(binaryPath);
        startInfo.ArgumentList.Add("-d");
        foreach (var node in code.PeerNodes)
        {
            startInfo.ArgumentList.Add("-p");
            startInfo.ArgumentList.Add(node);
        }
        startInfo.ArgumentList.Add("--network-name");
        startInfo.ArgumentList.Add(code.NetworkName);
        startInfo.ArgumentList.Add("--network-secret");
        startInfo.ArgumentList.Add(code.NetworkSecret);
        startInfo.ArgumentList.Add("--port-forward");
        startInfo.ArgumentList.Add(forwardRule);
        startInfo.ArgumentList.Add("--console-log-level");
        startInfo.ArgumentList.Add("info");

        DiagnosticLog.Info($"[EasyTier] Starting peer tunnel on local forward port {localForwardPort} -> {HostVirtualIp}:{code.HostPort}");

        var handle = LaunchProcess(startInfo);
        lock (gate)
        {
            activeHandle = handle;
        }

        try
        {
            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            waitCts.CancelAfter(PeerReadyWaitTimeout);

            var dhcpTask = handle.DhcpReadySource.Task;
            var peerTask = handle.PeerConnectedSource.Task;
            var exitTask = handle.ProcessExitSource.Task;
            var timeoutTask = Task.Delay(Timeout.Infinite, waitCts.Token);

            var first = await Task.WhenAny(dhcpTask, peerTask, exitTask, timeoutTask).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            if (first == exitTask || handle.Process.HasExited)
            {
                var reason = FormatEarlyExitError("无法建立 EasyTier 联机通道", handle);
                throw new InvalidOperationException(reason);
            }

            if (first == peerTask && !dhcpTask.IsCompleted)
            {
                using var graceCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                graceCts.CancelAfter(PeerPostConnectDhcpGrace);
                var second = await Task.WhenAny(dhcpTask, exitTask, Task.Delay(Timeout.Infinite, graceCts.Token)).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();

                if (second == exitTask || handle.Process.HasExited)
                {
                    var reason = FormatEarlyExitError("EasyTier 联机通道已退出", handle);
                    throw new InvalidOperationException(reason);
                }
            }

            if (!dhcpTask.IsCompleted)
            {
                throw new InvalidOperationException(peerTask.IsCompleted
                    ? "未找到该房间（房主可能已解散或房间码已过期）。"
                    : "无法连接 EasyTier 中继节点，请检查网络后重试。");
            }
            DiagnosticLog.Info("[EasyTier] Peer tunnel DHCP lease acquired; virtual link ready.");

            var url = $"ws://127.0.0.1:{localForwardPort}";
            roomCode = code.Encode();
            localForwardUrl = url;
            state = EasyTierTunnelState.Connected;
            return url;
        }
        catch (OperationCanceledException)
        {
            Stop();
            throw;
        }
        catch (Exception ex)
        {
            lastError = ex.Message;
            Stop();
            state = EasyTierTunnelState.Failed;
            throw;
        }
    }

    public IDisposable? DetachRunningProcess()
    {
        RunningHandle? detached;
        lock (gate)
        {
            detached = activeHandle;
            activeHandle = null;
        }
        roomCode = null;
        localForwardUrl = null;
        state = EasyTierTunnelState.Idle;
        return detached;
    }

    public void Stop()
    {
        DetachRunningProcess()?.Dispose();
    }

    public void Dispose()
    {
        Stop();
    }

    private static ProcessStartInfo CreateBaseStartInfo(string binaryPath)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = binaryPath,
            WorkingDirectory = Path.GetDirectoryName(binaryPath) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        var udpPort = AllocateFreeUdpPort();
        var tcpPort = AllocateFreeTcpPort();
        startInfo.ArgumentList.Add("--no-tun");
        startInfo.ArgumentList.Add("--use-smoltcp");
        startInfo.ArgumentList.Add("-l");
        startInfo.ArgumentList.Add($"udp://0.0.0.0:{udpPort}");
        startInfo.ArgumentList.Add("-l");
        startInfo.ArgumentList.Add($"tcp://0.0.0.0:{tcpPort}");
        startInfo.ArgumentList.Add("--bind-device");
        startInfo.ArgumentList.Add("false");
        startInfo.ArgumentList.Add("--latency-first");
        startInfo.ArgumentList.Add("--rpc-portal");
        startInfo.ArgumentList.Add("0");
        return startInfo;
    }

    private static RunningHandle LaunchProcess(ProcessStartInfo startInfo)
    {
        var process = new Process
        {
            StartInfo = startInfo,
            EnableRaisingEvents = true,
        };
        if (!process.Start())
            throw new InvalidOperationException("无法启动 easytier-core.exe。");

        ProcessJobObject? job = null;
        try
        {
            job = ProcessJobObject.TryAttach(process);
        }
        catch
        {
            job?.Dispose();
            job = null;
        }

        var handle = new RunningHandle(process, job);
        process.Exited += (_, _) => handle.ProcessExitSource.TrySetResult();

        _ = Task.Run(() => DrainOutputAsync(process.StandardOutput, handle, isError: false));
        _ = Task.Run(() => DrainOutputAsync(process.StandardError, handle, isError: true));

        if (process.HasExited)
            handle.ProcessExitSource.TrySetResult();

        return handle;
    }

    private static async Task DrainOutputAsync(StreamReader reader, RunningHandle handle, bool isError)
    {
        try
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                handle.RecordLine(line, isError);

                if (line.Contains("new peer connection added", StringComparison.OrdinalIgnoreCase)
                    || line.Contains("reconn result: Some(Ok(", StringComparison.OrdinalIgnoreCase))
                    handle.PeerConnectedSource.TrySetResult();
                if (line.Contains("dhcp ip changed", StringComparison.OrdinalIgnoreCase))
                    handle.DhcpReadySource.TrySetResult();

                var isTracingInfo = line.Contains(" INFO ", StringComparison.Ordinal);
                var isTracingWarn = line.Contains(" WARN ", StringComparison.Ordinal);
                var isTracingError = line.Contains(" ERROR ", StringComparison.Ordinal);
                var isStructured = isTracingInfo
                                   || isTracingWarn
                                   || isTracingError
                                   || line.Contains(" DEBUG ", StringComparison.Ordinal)
                                   || line.Contains(" TRACE ", StringComparison.Ordinal);

                if (isTracingError || (isError && !isStructured))
                {
                    DiagnosticLog.Warn($"[EasyTier] {line}");
                }
                else if (line.Contains("new peer connection added", StringComparison.OrdinalIgnoreCase)
                         || line.Contains("dhcp ip changed", StringComparison.OrdinalIgnoreCase)
                         || line.Contains("reconn_tasks done", StringComparison.OrdinalIgnoreCase)
                         || line.Contains("listener port mapping", StringComparison.OrdinalIgnoreCase))
                {
                    DiagnosticLog.Info($"[EasyTier] {line}");
                }
            }
        }
        catch
        {
            // process torn down while reading
        }
    }

    private static string FormatEarlyExitError(string prefix, RunningHandle handle)
    {
        int? exitCode = null;
        try
        {
            if (handle.Process.HasExited)
                exitCode = handle.Process.ExitCode;
        }
        catch
        {
            // ignore race reading ExitCode
        }

        var tail = handle.GetLastInterestingLine();
        DiagnosticLog.Warn(
            $"[EasyTier] Process exited early (exitCode={(exitCode.HasValue ? $"0x{exitCode.Value:X8}" : "unknown")}, lastLine={tail ?? "<none>"}).");

        if (exitCode == unchecked((int)0xC0000135))
            return $"{prefix}：缺少运行依赖文件，请点击“更新”重新下载 EasyTier 组件。";
        if (!string.IsNullOrEmpty(tail))
            return $"{prefix}：{tail}";
        return exitCode.HasValue
            ? $"{prefix}（退出码 0x{exitCode.Value:X8}）。"
            : $"{prefix}。";
    }

    private static int AllocateFreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static int AllocateFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Any, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static int AllocateFreeUdpPort()
    {
        using var udp = new UdpClient(0);
        return ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
    }

    private sealed record RelayCandidate(string Uri, string Meta, int UptimePing, bool PreferUnthrottled, bool IsCrossBorder);

    private static async Task<IReadOnlyList<string>> ResolveRelayNodesAsync(CancellationToken ct)
    {
        var candidateMap = new Dictionary<string, RelayCandidate>(StringComparer.OrdinalIgnoreCase);

        foreach (var builtin in EasyTierRoomCode.BuiltinNodes)
        {
            candidateMap[builtin] = new RelayCandidate(
                builtin,
                builtin,
                UptimePing: 500,
                PreferUnthrottled: !builtin.Contains("kivotos", StringComparison.OrdinalIgnoreCase),
                IsCrossBorder: IsCrossBorderNode(builtin, builtin));
        }

        try
        {
            using var queryCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            queryCts.CancelAfter(UptimeQueryTimeout);

            using var client = new HttpClient { Timeout = UptimeQueryTimeout };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("UmadLab-EasyTier/1.0");

            var summaryTask = client.GetStringAsync(UptimeSummaryUrl, queryCts.Token);
            var heartbeatTask = client.GetStringAsync(UptimeHeartbeatUrl, queryCts.Token);
            await Task.WhenAll(summaryTask, heartbeatTask).ConfigureAwait(false);

            using var summaryDoc = JsonDocument.Parse(summaryTask.Result);
            using var heartbeatDoc = JsonDocument.Parse(heartbeatTask.Result);

            var monitors = new Dictionary<int, (string Uri, string Meta)>();
            if (summaryDoc.RootElement.TryGetProperty("publicGroupList", out var groups) && groups.ValueKind == JsonValueKind.Array)
            {
                foreach (var group in groups.EnumerateArray())
                {
                    if (!group.TryGetProperty("monitorList", out var list) || list.ValueKind != JsonValueKind.Array)
                        continue;
                    foreach (var mon in list.EnumerateArray())
                    {
                        if (!mon.TryGetProperty("id", out var idProp) || !idProp.TryGetInt32(out var id))
                            continue;
                        var name = mon.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? "" : "";
                        var match = NodeUriRegex.Match(name);
                        if (!match.Success) continue;
                        var uri = match.Value;
                        if (!EasyTierRoomCode.IsValidPeerNodeUri(uri)) continue;

                        var meta = name;
                        if (mon.TryGetProperty("tags", out var tagsProp) && tagsProp.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var tag in tagsProp.EnumerateArray())
                            {
                                if (tag.TryGetProperty("name", out var tagName))
                                    meta += " " + tagName.GetString();
                            }
                        }

                        if (IsRestrictedOrIpv6Node(meta, uri)) continue;
                        monitors[id] = (uri, meta);
                    }
                }
            }

            if (heartbeatDoc.RootElement.TryGetProperty("heartbeatList", out var hbList) && hbList.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in hbList.EnumerateObject())
                {
                    if (!int.TryParse(prop.Name, out var id) || !monitors.TryGetValue(id, out var info))
                        continue;
                    if (prop.Value.ValueKind != JsonValueKind.Array || prop.Value.GetArrayLength() == 0)
                        continue;

                    var latest = prop.Value[prop.Value.GetArrayLength() - 1];
                    var status = latest.TryGetProperty("status", out var stProp) && stProp.TryGetInt32(out var st) ? st : 0;
                    var ping = latest.TryGetProperty("ping", out var pingProp) && pingProp.TryGetInt32(out var p) ? p : int.MaxValue;
                    if (status != 1 || ping <= 0) continue;

                    var preferUnthrottled = !info.Meta.Contains("限速", StringComparison.OrdinalIgnoreCase);
                    var crossBorder = IsCrossBorderNode(info.Uri, info.Meta);
                    candidateMap[info.Uri] = new RelayCandidate(info.Uri, info.Meta, ping, preferUnthrottled, crossBorder);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Keep built-in candidates and still probe them locally.
        }

        var probeTasks = candidateMap.Values
            .Select(async c => (Candidate: c, LocalMs: await ProbeLocalTcpLatencyMsAsync(c.Uri, ct).ConfigureAwait(false)))
            .ToArray();
        var probed = await Task.WhenAll(probeTasks).ConfigureAwait(false);

        var reachable = probed
            .Where(x => x.LocalMs.HasValue)
            .Select(x => (x.Candidate, LocalMs: x.LocalMs, RankMs: ComputeRankScoreMs(x.Candidate, x.LocalMs!.Value)))
            .OrderByDescending(x => x.Candidate.PreferUnthrottled)
            .ThenBy(x => x.RankMs)
            .ToList();

        if (reachable.Count == 0)
            return DefaultComplementaryFallback;

        var selected = new List<(string Uri, int LocalMs, int RankMs)>(3);
        var seenUris = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd((RelayCandidate Candidate, int? LocalMs, int RankMs) item)
        {
            if (selected.Count >= 3 || !item.LocalMs.HasValue || !seenUris.Add(item.Candidate.Uri))
                return;
            selected.Add((item.Candidate.Uri, item.LocalMs.Value, item.RankMs));
            if (Uri.TryCreate(item.Candidate.Uri, UriKind.Absolute, out var u))
                seenHosts.Add(u.Host);
        }

        // Slot 1: Best cross-border / global-accelerated node (helps mixed CN + HK/Macau rooms).
        var crossBorderBest = reachable
            .Where(x => x.Candidate.IsCrossBorder)
            .OrderBy(x => x.RankMs)
            .FirstOrDefault();
        if (crossBorderBest.Candidate != null)
            TryAdd(crossBorderBest);

        // Slot 2: Lowest local-RTT unthrottled node not yet selected.
        foreach (var item in reachable)
        {
            if (selected.Count >= 2) break;
            if (!item.Candidate.PreferUnthrottled) continue;
            TryAdd(item);
        }

        // Slot 3: Next lowest local-RTT node on a distinct host (prefers unthrottled).
        foreach (var item in reachable)
        {
            if (selected.Count >= 3) break;
            if (Uri.TryCreate(item.Candidate.Uri, UriKind.Absolute, out var u) && seenHosts.Contains(u.Host))
                continue;
            TryAdd(item);
        }

        // Fill remaining slots from any reachable node if < 3 distinct hosts responded.
        foreach (var item in reachable)
        {
            if (selected.Count >= 3) break;
            TryAdd(item);
        }

        if (selected.Count == 0)
            return DefaultComplementaryFallback;

        DiagnosticLog.Info(
            $"[EasyTier] Selected relay nodes: {string.Join(", ", selected.Select(s => s.RankMs != s.LocalMs ? $"{s.Uri} ({s.LocalMs}ms, rank={s.RankMs}ms)" : $"{s.Uri} ({s.LocalMs}ms)"))}");
        return selected.Select(s => s.Uri).ToArray();
    }

    private static int ComputeRankScoreMs(RelayCandidate candidate, int localMs)
    {
        // Local accelerators/transparent proxies often ACK TCP SYN in <= 6ms locally regardless
        // of real WAN distance. Use uptime ping as a floor to avoid ranking slow proxied nodes #1.
        if (candidate.Uri.StartsWith("tcp://", StringComparison.OrdinalIgnoreCase) && localMs <= 6)
            return Math.Max(localMs, Math.Clamp(candidate.UptimePing, 40, 250));
        return localMs;
    }

    private static async Task<int?> ProbeLocalTcpLatencyMsAsync(string uri, CancellationToken ct)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed)) return null;
        var scheme = parsed.Scheme.ToLowerInvariant();
        if (scheme is not ("tcp" or "ws" or "wss")) return null;

        var port = parsed.Port > 0
            ? parsed.Port
            : scheme == "wss" ? 443 : scheme == "ws" ? 80 : 11010;

        try
        {
            using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            probeCts.CancelAfter(LocalProbeTimeoutMs);

            var addresses = await Dns.GetHostAddressesAsync(parsed.Host, probeCts.Token).ConfigureAwait(false);
            var targetIp = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                           ?? addresses.FirstOrDefault();
            if (targetIp == null) return null;

            using var tcp = new TcpClient(targetIp.AddressFamily);
            var sw = Stopwatch.StartNew();
            await tcp.ConnectAsync(targetIp, port, probeCts.Token).ConfigureAwait(false);
            if (scheme == "wss")
            {
                await using var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: true);
                await ssl.AuthenticateAsClientAsync(
                    new SslClientAuthenticationOptions { TargetHost = parsed.Host },
                    probeCts.Token).ConfigureAwait(false);
            }
            sw.Stop();
            return (int)Math.Max(1, sw.ElapsedMilliseconds);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsCrossBorderNode(string uri, string meta)
    {
        if (uri.Contains("chinokou.cn", StringComparison.OrdinalIgnoreCase))
            return true;

        return meta.Contains("edgeone", StringComparison.OrdinalIgnoreCase)
               || meta.Contains("anycast", StringComparison.OrdinalIgnoreCase)
               || meta.Contains("跨网", StringComparison.Ordinal)
               || meta.Contains("bgp", StringComparison.OrdinalIgnoreCase)
               || meta.Contains("香港", StringComparison.Ordinal)
               || meta.Contains("hk", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsRestrictedOrIpv6Node(string meta, string uri)
    {
        if (meta.Contains("禁中转", StringComparison.Ordinal)
            || meta.Contains("禁止中转", StringComparison.Ordinal)
            || meta.Contains("只转发", StringComparison.Ordinal)
            || meta.Contains("仅转发", StringComparison.Ordinal)
            || meta.Contains("[后端]", StringComparison.Ordinal)
            || meta.Contains("[web]", StringComparison.OrdinalIgnoreCase)
            || meta.Contains("[海外]", StringComparison.Ordinal)
            || meta.Contains("IPv6", StringComparison.OrdinalIgnoreCase)
            || meta.Contains("v6", StringComparison.OrdinalIgnoreCase))
            return true;

        return uri.Contains('[') && uri.Contains(']');
    }

    private sealed class RunningHandle : IDisposable
    {
        private readonly object linesGate = new();
        private readonly Queue<string> recentLines = new(16);
        private readonly ProcessJobObject? job;
        private int disposed;

        public RunningHandle(Process process, ProcessJobObject? job)
        {
            Process = process;
            this.job = job;
        }

        public Process Process { get; }
        public TaskCompletionSource PeerConnectedSource { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource DhcpReadySource { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ProcessExitSource { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void RecordLine(string line, bool isError)
        {
            lock (linesGate)
            {
                if (recentLines.Count >= 12)
                    recentLines.Dequeue();
                recentLines.Enqueue(isError ? line : line.Trim());
            }
        }

        public string? GetLastInterestingLine()
        {
            lock (linesGate)
            {
                return recentLines.LastOrDefault();
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;

            try
            {
                if (!Process.HasExited)
                    Process.Kill(entireProcessTree: true);
            }
            catch
            {
                // process may have exited concurrently
            }

            try
            {
                Process.Dispose();
            }
            catch
            {
                // ignore dispose errors
            }

            job?.Dispose();
        }
    }

    // Ensures easytier-core.exe terminates immediately if the host process crashes or hits FailFast.
    private sealed class ProcessJobObject : IDisposable
    {
        private const uint JobObjectLimitKillOnJobClose = 0x00002000;
        private const int JobObjectExtendedLimitInformationClass = 9;

        private IntPtr handle;

        private ProcessJobObject(IntPtr handle)
        {
            this.handle = handle;
        }

        public static ProcessJobObject? TryAttach(Process process)
        {
            var hJob = CreateJobObjectW(IntPtr.Zero, null);
            if (hJob == IntPtr.Zero) return null;

            try
            {
                var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                info.BasicLimitInformation.LimitFlags = JobObjectLimitKillOnJobClose;
                var size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
                var ptr = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.StructureToPtr(info, ptr, false);
                    if (!SetInformationJobObject(hJob, JobObjectExtendedLimitInformationClass, ptr, (uint)size))
                    {
                        DiagnosticLog.Warn("[EasyTier] SetInformationJobObject failed; relying on explicit shutdown.");
                        CloseHandle(hJob);
                        return null;
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(ptr);
                }

                if (!AssignProcessToJobObject(hJob, process.Handle))
                {
                    DiagnosticLog.Warn("[EasyTier] AssignProcessToJobObject failed; relying on explicit shutdown.");
                    CloseHandle(hJob);
                    return null;
                }

                return new ProcessJobObject(hJob);
            }
            catch
            {
                CloseHandle(hJob);
                return null;
            }
        }

        public void Dispose()
        {
            var h = Interlocked.Exchange(ref handle, IntPtr.Zero);
            if (h != IntPtr.Zero)
                CloseHandle(h);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(
            IntPtr hJob,
            int jobObjectInformationClass,
            IntPtr lpJobObjectInformation,
            uint cbJobObjectInformationLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }
    }
}
