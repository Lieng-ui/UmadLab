using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using AnoMech.Core;
using AnoMech.Network;

namespace AnoMech.Multiplayer;

public sealed record DiscoveredLanRoom(
    string RoomId,
    string HostName,
    string Ip,
    int Port,
    int Players,
    int MaxPlayers,
    string ScenarioName,
    int ProtocolVersion,
    long LastSeenTickMs);

public sealed class LanRoomDiscovery : IDisposable
{
    public const int DiscoveryPort = 7891;
    private const int BeaconIntervalMs = 1500;
    private const long RoomExpiryMs = 5500;
    private const int MaxPlayersPerRoom = 8;

    private const string BeaconType = "umad_lan_beacon";
    private const string ProbeType = "umad_lan_probe";
    private const string ByeType = "umad_lan_bye";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed record DiscoveryPacket(
        string Type,
        string? RoomId = null,
        string? HostName = null,
        string? Ip = null,
        int Port = 0,
        int Players = 0,
        int MaxPlayers = MaxPlayersPerRoom,
        string? ScenarioName = null,
        int ProtocolVersion = RelayWire.Version);

    private readonly string instanceId = Guid.NewGuid().ToString("N");
    private readonly ConcurrentDictionary<string, DiscoveredLanRoom> discoveredRooms = new(StringComparer.Ordinal);
    private readonly object lifecycleLock = new();

    private UdpClient? udp;
    private CancellationTokenSource? listenCts;
    private Task? receiveTask;

    private CancellationTokenSource? broadcastCts;
    private int broadcastRelayPort;
    private Func<(string HostName, int Players, string ScenarioName)>? broadcastInfoProvider;
    private bool disposed;

    public void EnsureListening()
    {
        lock (lifecycleLock)
        {
            if (disposed || udp != null) return;

            try
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                socket.EnableBroadcast = true;
                socket.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));

                udp = new UdpClient { Client = socket };
                listenCts = new CancellationTokenSource();
                var token = listenCts.Token;
                receiveTask = Task.Run(() => ReceiveLoopAsync(udp, token), token);
                DiagnosticLog.Info($"[LanRoomDiscovery] Listening on UDP :{DiscoveryPort}.");
            }
            catch (Exception e)
            {
                DiagnosticLog.Warn($"[LanRoomDiscovery] Failed to bind UDP :{DiscoveryPort} (send-only fallback): {e.Message}");
                udp?.Dispose();
                udp = null;
                listenCts?.Dispose();
                listenCts = null;
                return;
            }
        }

        SendProbe();
    }

    public void StartBroadcasting(int relayPort, Func<(string HostName, int Players, string ScenarioName)> infoProvider)
    {
        if (disposed) return;
        EnsureListening();

        CancellationToken token;
        lock (lifecycleLock)
        {
            broadcastCts?.Cancel();
            broadcastCts?.Dispose();
            broadcastRelayPort = relayPort;
            broadcastInfoProvider = infoProvider;
            broadcastCts = new CancellationTokenSource();
            token = broadcastCts.Token;
        }

        _ = Task.Run(() => BroadcastLoopAsync(token), token);
    }

    public void StopBroadcasting()
    {
        var wasBroadcasting = false;
        lock (lifecycleLock)
        {
            if (broadcastCts != null)
            {
                wasBroadcasting = true;
                broadcastCts.Cancel();
                broadcastCts.Dispose();
                broadcastCts = null;
            }
            broadcastInfoProvider = null;
            broadcastRelayPort = 0;
        }

        if (wasBroadcasting)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    var bye = JsonSerializer.SerializeToUtf8Bytes(new DiscoveryPacket(ByeType, RoomId: instanceId), JsonOptions);
                    SendBroadcastPayload(bye);
                }
                catch
                {
                    // best-effort
                }
            });
        }
    }

    public void SendProbe()
    {
        if (disposed) return;
        _ = Task.Run(() =>
        {
            try
            {
                var probe = JsonSerializer.SerializeToUtf8Bytes(new DiscoveryPacket(ProbeType, RoomId: instanceId), JsonOptions);
                SendBroadcastPayload(probe);
            }
            catch (Exception e)
            {
                DiagnosticLog.Debug($"[LanRoomDiscovery] SendProbe failed: {e.Message}");
            }
        });
    }

    public IReadOnlyList<DiscoveredLanRoom> GetRooms()
    {
        var now = Environment.TickCount64;
        var list = new List<DiscoveredLanRoom>();
        foreach (var (key, room) in discoveredRooms)
        {
            if (now - room.LastSeenTickMs > RoomExpiryMs)
            {
                discoveredRooms.TryRemove(key, out _);
                continue;
            }
            list.Add(room);
        }

        list.Sort((a, b) =>
        {
            var cmp = string.Compare(a.HostName, b.HostName, StringComparison.OrdinalIgnoreCase);
            return cmp != 0 ? cmp : string.CompareOrdinal(a.Ip, b.Ip);
        });
        return list;
    }

    public void ClearRooms() => discoveredRooms.Clear();

    private async Task BroadcastLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested && !disposed)
        {
            try
            {
                var status = EmbeddedRelay.DetectRadminStatus();
                if (status.Kind == RadminStatusKind.Ready && BuildBeaconPayload(status.Ip) is { } payload)
                    SendBroadcastPayload(payload);
            }
            catch (Exception e)
            {
                DiagnosticLog.Debug($"[LanRoomDiscovery] Broadcast iteration failed: {e.Message}");
            }

            try { await Task.Delay(BeaconIntervalMs, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task ReceiveLoopAsync(UdpClient client, CancellationToken token)
    {
        while (!token.IsCancellationRequested && !disposed)
        {
            UdpReceiveResult result;
            try
            {
                result = await client.ReceiveAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception e)
            {
                if (!token.IsCancellationRequested && !disposed)
                    DiagnosticLog.Debug($"[LanRoomDiscovery] Receive error: {e.Message}");
                continue;
            }

            try
            {
                HandlePacket(client, result);
            }
            catch (Exception e)
            {
                DiagnosticLog.Debug($"[LanRoomDiscovery] HandlePacket error: {e.Message}");
            }
        }
    }

    private void HandlePacket(UdpClient client, UdpReceiveResult result)
    {
        DiscoveryPacket? packet;
        try
        {
            packet = JsonSerializer.Deserialize<DiscoveryPacket>(result.Buffer, JsonOptions);
        }
        catch (JsonException)
        {
            return;
        }
        if (packet == null) return;

        if (packet.Type == ProbeType)
        {
            if (string.Equals(packet.RoomId, instanceId, StringComparison.Ordinal)) return;
            var radmin = EmbeddedRelay.DetectRadminStatus();
            if (radmin.Kind != RadminStatusKind.Ready) return;
            if (BuildBeaconPayload(radmin.Ip) is { } beacon)
            {
                try { client.Send(beacon, beacon.Length, new IPEndPoint(result.RemoteEndPoint.Address, DiscoveryPort)); }
                catch { /* best-effort unicast reply */ }
            }
            return;
        }

        if (packet.Type == ByeType)
        {
            if (!string.IsNullOrEmpty(packet.RoomId))
                discoveredRooms.TryRemove(packet.RoomId, out _);
            return;
        }

        if (packet.Type != BeaconType) return;
        if (string.IsNullOrEmpty(packet.RoomId) || string.Equals(packet.RoomId, instanceId, StringComparison.Ordinal)) return;
        if (packet.Port is < 1 or > 65535) return;

        var remoteIp = result.RemoteEndPoint.Address;
        if (remoteIp.IsIPv4MappedToIPv6) remoteIp = remoteIp.MapToIPv4();

        var reachableIp = remoteIp.ToString();
        if (IPAddress.IsLoopback(remoteIp) && !string.IsNullOrWhiteSpace(packet.Ip) && IPAddress.TryParse(packet.Ip, out var parsedPayloadIp))
            reachableIp = parsedPayloadIp.ToString();

        var room = new DiscoveredLanRoom(
            packet.RoomId,
            string.IsNullOrWhiteSpace(packet.HostName) ? reachableIp : packet.HostName,
            reachableIp,
            packet.Port,
            Math.Clamp(packet.Players, 1, Math.Max(1, packet.MaxPlayers)),
            Math.Max(1, packet.MaxPlayers),
            packet.ScenarioName ?? string.Empty,
            packet.ProtocolVersion,
            Environment.TickCount64);

        discoveredRooms[packet.RoomId] = room;
    }

    private byte[]? BuildBeaconPayload(string? ip)
    {
        Func<(string HostName, int Players, string ScenarioName)>? provider;
        int port;
        lock (lifecycleLock)
        {
            provider = broadcastInfoProvider;
            port = broadcastRelayPort;
        }
        if (provider == null || port <= 0) return null;

        var (hostName, players, scenarioName) = provider();
        var packet = new DiscoveryPacket(
            BeaconType,
            RoomId: instanceId,
            HostName: hostName,
            Ip: ip,
            Port: port,
            Players: players,
            MaxPlayers: MaxPlayersPerRoom,
            ScenarioName: scenarioName,
            ProtocolVersion: RelayWire.Version);

        return JsonSerializer.SerializeToUtf8Bytes(packet, JsonOptions);
    }

    private static void SendBroadcastPayload(byte[] payload)
    {
        var targets = EmbeddedRelay.GetBroadcastTargets();
        foreach (var (localIp, broadcastIp) in targets)
        {
            try
            {
                using var sender = new UdpClient(new IPEndPoint(localIp, 0)) { EnableBroadcast = true };
                sender.Send(payload, payload.Length, new IPEndPoint(broadcastIp, DiscoveryPort));
                if (!broadcastIp.Equals(IPAddress.Broadcast))
                    sender.Send(payload, payload.Length, new IPEndPoint(IPAddress.Broadcast, DiscoveryPort));
            }
            catch
            {
                // Ignore per-interface broadcast failure so other adapters (Radmin VPN) still deliver.
            }
        }
    }

    public void Dispose()
    {
        StopBroadcasting();
        lock (lifecycleLock)
        {
            if (disposed) return;
            disposed = true;
            listenCts?.Cancel();
            listenCts?.Dispose();
            listenCts = null;
            udp?.Dispose();
            udp = null;
        }
    }
}
