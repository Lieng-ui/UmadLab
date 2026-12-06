using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace AnoMech.Multiplayer;

// Self-contained room code encoding the host relay port, ephemeral EasyTier virtual network
// credentials, and the public relay nodes so peers join the exact same virtual network with one code.
public sealed class EasyTierRoomCode
{
    public const string Prefix = "UMAD-";
    private const byte CurrentVersion = 1;
    private const int HeaderBytes = 19; // version(1) + port(2) + netId(6) + secret(8) + mask(1) + extraCount(1)
    private const int MaxPeerNodes = 4;
    private const int MaxNodeUriBytes = 128;

    private static readonly HashSet<string> AllowedSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "tcp",
        "udp",
        "ws",
        "wss",
        "wg",
        "quic",
        "faketcp",
    };

    public static readonly string[] BuiltinNodes =
    {
        "tcp://et1.fuis.top:11010",
        "tcp://easytier.weiai.org.cn:11010",
        "tcp://183.230.36.171:11010",
        "tcp://et-cn-02.kivotos.online:11010",
        "wss://et.chinokou.cn",
        "tcp://225284.xyz:11010",
    };

    private readonly byte[] netId;
    private readonly byte[] secret;

    private EasyTierRoomCode(int hostPort, byte[] netId, byte[] secret, IReadOnlyList<string> peerNodes)
    {
        HostPort = hostPort;
        this.netId = netId;
        this.secret = secret;
        PeerNodes = peerNodes;
        NetworkName = $"umad-{Convert.ToHexString(netId).ToLowerInvariant()}";
        NetworkSecret = Convert.ToHexString(secret).ToLowerInvariant();
    }

    public int HostPort { get; }
    public string NetworkName { get; }
    public string NetworkSecret { get; }
    public IReadOnlyList<string> PeerNodes { get; }

    public static bool IsValidPeerNodeUri(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri)) return false;
        if (Encoding.UTF8.GetByteCount(uri) > MaxNodeUriBytes) return false;
        foreach (var ch in uri)
        {
            if (ch < 0x21 || ch > 0x7E || ch is '"' or '\'' or '`' or '<' or '>')
                return false;
        }
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed)) return false;
        if (!AllowedSchemes.Contains(parsed.Scheme)) return false;
        if (parsed.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4)) return false;
        if (string.IsNullOrWhiteSpace(parsed.Host)) return false;
        foreach (var ch in parsed.Host)
        {
            if (!((ch is >= 'a' and <= 'z') || (ch is >= 'A' and <= 'Z') || (ch is >= '0' and <= '9') || ch is '.' or '-'))
                return false;
        }
        return true;
    }

    public static EasyTierRoomCode Create(int hostPort, IReadOnlyList<string> peerNodes)
    {
        if (hostPort is < 1 or > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(hostPort));

        var selected = new List<string>(3);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in peerNodes)
        {
            var trimmed = node?.Trim();
            if (string.IsNullOrEmpty(trimmed) || !IsValidPeerNodeUri(trimmed) || !seen.Add(trimmed))
                continue;
            selected.Add(trimmed);
            if (selected.Count >= 3) break;
        }

        if (selected.Count == 0)
        {
            for (var i = 0; i < 3 && i < BuiltinNodes.Length; i++)
                selected.Add(BuiltinNodes[i]);
        }

        var netId = RandomNumberGenerator.GetBytes(6);
        var secret = RandomNumberGenerator.GetBytes(8);
        return new EasyTierRoomCode(hostPort, netId, secret, selected);
    }

    public string Encode()
    {
        byte builtinMask = 0;
        var extraNodes = new List<byte[]>();

        foreach (var node in PeerNodes)
        {
            var builtinIdx = Array.FindIndex(BuiltinNodes, n => string.Equals(n, node, StringComparison.OrdinalIgnoreCase));
            if (builtinIdx is >= 0 and < 8)
            {
                builtinMask |= (byte)(1 << builtinIdx);
                continue;
            }

            if (extraNodes.Count < 3)
                extraNodes.Add(Encoding.UTF8.GetBytes(node));
        }

        var totalBytes = HeaderBytes;
        foreach (var extra in extraNodes)
            totalBytes += 1 + extra.Length;

        var buffer = new byte[totalBytes];
        buffer[0] = CurrentVersion;
        buffer[1] = (byte)(HostPort >> 8);
        buffer[2] = (byte)(HostPort & 0xFF);
        Buffer.BlockCopy(netId, 0, buffer, 3, 6);
        Buffer.BlockCopy(secret, 0, buffer, 9, 8);
        buffer[17] = builtinMask;
        buffer[18] = (byte)extraNodes.Count;

        var offset = HeaderBytes;
        foreach (var extra in extraNodes)
        {
            buffer[offset++] = (byte)extra.Length;
            Buffer.BlockCopy(extra, 0, buffer, offset, extra.Length);
            offset += extra.Length;
        }

        var base64Url = Convert.ToBase64String(buffer)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
        return Prefix + base64Url;
    }

    public static bool TryParse(string? raw, out EasyTierRoomCode? result, out string? error)
    {
        result = null;
        error = null;

        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "请输入有效的 EasyTier 房间码。";
            return false;
        }

        var cleaned = raw.Trim().Trim('"', '\'', '`', '“', '”');
        if (!cleaned.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            error = "房间码格式不正确，请重新复制。";
            return false;
        }

        var body = cleaned[Prefix.Length..].Trim();
        if (body.Length == 0)
        {
            error = "房间码不完整，请重新复制。";
            return false;
        }

        var padded = body.Replace('-', '+').Replace('_', '/');
        var mod = padded.Length % 4;
        if (mod == 1)
        {
            error = "房间码格式不正确，请重新复制。";
            return false;
        }
        if (mod > 0) padded = padded.PadRight(padded.Length + (4 - mod), '=');

        byte[] payload;
        try
        {
            payload = Convert.FromBase64String(padded);
        }
        catch (FormatException)
        {
            error = "房间码格式不正确，请重新复制。";
            return false;
        }

        if (payload.Length < HeaderBytes || payload[0] != CurrentVersion)
        {
            error = "房间码无效或版本不兼容。";
            return false;
        }

        var port = (payload[1] << 8) | payload[2];
        if (port is < 1 or > ushort.MaxValue)
        {
            error = "房间码中的端口信息无效。";
            return false;
        }

        var netId = new byte[6];
        var secret = new byte[8];
        Buffer.BlockCopy(payload, 3, netId, 0, 6);
        Buffer.BlockCopy(payload, 9, secret, 0, 8);

        var builtinMask = payload[17];
        var extraCount = payload[18];
        if (extraCount > 3)
        {
            error = "房间码格式不正确，请重新复制。";
            return false;
        }

        var nodes = new List<string>(MaxPeerNodes);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < BuiltinNodes.Length && i < 8; i++)
        {
            if ((builtinMask & (1 << i)) != 0 && seen.Add(BuiltinNodes[i]))
                nodes.Add(BuiltinNodes[i]);
        }

        var offset = HeaderBytes;
        for (var i = 0; i < extraCount; i++)
        {
            if (offset >= payload.Length)
            {
                error = "房间码已截断，请重新复制。";
                return false;
            }

            var len = payload[offset++];
            if (len == 0 || len > MaxNodeUriBytes || offset + len > payload.Length)
            {
                error = "房间码格式不正确，请重新复制。";
                return false;
            }

            var uri = Encoding.UTF8.GetString(payload, offset, len);
            offset += len;
            if (!IsValidPeerNodeUri(uri))
            {
                error = "房间码中包含无效的节点地址。";
                return false;
            }
            if (seen.Add(uri) && nodes.Count < MaxPeerNodes)
                nodes.Add(uri);
        }

        if (offset != payload.Length || nodes.Count is < 1 or > MaxPeerNodes)
        {
            error = "房间码格式不正确或缺少中继节点。";
            return false;
        }

        result = new EasyTierRoomCode(port, netId, secret, nodes);
        return true;
    }
}
