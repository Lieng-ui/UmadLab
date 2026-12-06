using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using AnoMech.Core;
using AnoMech.Core.Native.Implementations;
using AnoMech.Multiplayer;
using AnoMech.Network;
using AnoMech.Scenarios;
using AnoMech.Scenarios.Umad.FullEncounter;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace AnoMech.Windows;

// The multiplayer parts of the main window: the dedicated tab, the session strip under the
// scenario header, and the session's Start button and scenario settings.
internal sealed class MultiplayerUi
{
    private enum LobbyView
    {
        Home,
        JoinRoom,
    }

    private enum TransportPage
    {
        Select,
        EasyTier,
        Radmin,
    }

    internal static readonly Vector4 GoodColor = new(0.4f, 0.9f, 0.4f, 1f);
    internal static readonly Vector4 WarnColor = new(1f, 0.7f, 0.3f, 1f);
    internal static readonly Vector4 BadColor = new(1f, 0.4f, 0.4f, 1f);
    internal static readonly Vector4 MutedColor = new(0.6f, 0.6f, 0.6f, 1f);
    private static readonly Vector4 CodeColor = new(1f, 0.85f, 0.3f, 1f);
    private const string LockedWhileRunning = "战斗进行中已锁定，修改将在下次开始生效。";
    private const long AutoProbeIntervalMs = 3000;

    private readonly Plugin plugin;
    private readonly MultiplayerManager mp;
    private TransportPage transportPage = TransportPage.Select;
    private LobbyView lobbyView = LobbyView.Home;
    private string? embeddedError;
    private string easyTierRoomCode = string.Empty;
    private long easyTierCopiedUntilMs;
    private long lastAutoProbeTickMs;

    internal MultiplayerUi(Plugin plugin)
    {
        this.plugin = plugin;
        mp = Plugin.Multiplayer;
    }

    // ObjectTable.LocalPlayer is main-thread-only, so the name is read at Host/Join time.
    private void UseCharacterName()
    {
        if (Plugin.ObjectTable.LocalPlayer?.Name.TextValue is { Length: > 0 } name)
            mp.DisplayName = name;
    }

    private static RadminStatus RefreshRadminStatus(bool force) => EmbeddedRelay.GetCachedRadminStatus(force);

    // ---- Dedicated 「联机」 Tab ----------------------------------------------------------

    internal void DrawMultiplayerTab(ScenarioSelection? selection, string? currentScenarioLabel)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var radmin = RefreshRadminStatus(force: false);

        if (!mp.InSession)
        {
            switch (transportPage)
            {
                case TransportPage.EasyTier:
                    DrawEasyTierLobbyTab(scale);
                    break;
                case TransportPage.Radmin:
                    DrawRadminLobbyTab(radmin, scale);
                    break;
                default:
                    DrawTransportSelectView(radmin, scale);
                    break;
            }
            return;
        }

        lobbyView = LobbyView.Home;
        embeddedError = null;
        mp.EasyTierError = null;
        DrawSessionStrip();
        DrawSessionMessages(selection, showStartBlocked: false);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        if (SettingsGrid.Begin("##mp-room-summary"))
        {
            SettingsGrid.Row("当前场景");
            ImGui.AlignTextToFramePadding();
            if (string.IsNullOrEmpty(currentScenarioLabel))
            {
                ImGui.TextDisabled("未选择");
            }
            else
            {
                ImGui.TextUnformatted(currentScenarioLabel);
                if (selection?.Scenario is { SupportsMultiplayer: false })
                {
                    ImGui.SameLine();
                    ImGui.TextDisabled("（暂未适配联机）");
                }
            }

            if (mp.ActiveTransport == MultiplayerTransport.EasyTier && mp.EasyTierRoomCode is { Length: > 0 } roomCode)
            {
                SettingsGrid.Row("房间码");
                ImGui.AlignTextToFramePadding();
                var preview = roomCode.Length > 28 ? roomCode[..28] + "..." : roomCode;
                ImGui.TextColored(CodeColor, preview);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(roomCode);
                ImGui.SameLine();
                if (ImGui.SmallButton("复制房间码##mp_et_copy"))
                {
                    ImGui.SetClipboardText(roomCode);
                    easyTierCopiedUntilMs = Environment.TickCount64 + 2000;
                }
                if (Environment.TickCount64 < easyTierCopiedUntilMs)
                {
                    ImGui.SameLine();
                    ImGui.TextColored(GoodColor, "已复制");
                }
            }

            SettingsGrid.Row($"房间中（{mp.Session.Names.Count}/8）");
            DrawRoomMembers(mp, radmin);

            SettingsGrid.End();
        }

        ImGui.Spacing();
        ImGui.TextDisabled(mp.ActiveTransport == MultiplayerTransport.EasyTier
            ? "将房间码发给队友即可加入当前房间。"
            : "请确认已加入同一 Radmin 网络");
        ImGui.TextDisabled("请房主在左侧选择模拟阶段，调节相关设置，完成后点击开始。");
    }

    private static void DrawRoomMembers(MultiplayerManager mp, RadminStatus radmin)
    {
        if (mp.Session.Names.Count == 0)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("等待同步...");
            return;
        }

        var peers = mp.Session.Names.Keys
            .OrderByDescending(id => id == mp.Session.HostId)
            .ThenByDescending(id => id == mp.MyPeerId)
            .ThenBy(mp.Session.NameOf, StringComparer.Ordinal);

        var first = true;
        foreach (var peerId in peers)
        {
            var isHostRow = peerId == mp.Session.HostId;
            var isMe = peerId == mp.MyPeerId;
            ImGui.PushID(peerId.ToString());
            if (first)
            {
                ImGui.AlignTextToFramePadding();
                first = false;
            }

            if (isMe)
            {
                Vector4 selfColor;
                string selfTooltip;
                if (!mp.IsConnected)
                {
                    selfColor = mp.IsReconnecting ? WarnColor : BadColor;
                    selfTooltip = mp.IsReconnecting ? "正在重连联机房间..." : "当前未连接到联机房间。";
                }
                else if (mp.IsRadminRequiredAndOffline)
                {
                    selfColor = BadColor;
                    selfTooltip = mp.Embedded.IsRunning
                        ? "Radmin 已关闭或离线，队友将无法连接当前房间。"
                        : "Radmin 已关闭或离线，与房主的连接已断开。";
                }
                else
                {
                    selfColor = GoodColor;
                    selfTooltip = !mp.IsHost && mp.GetPeerStatus(peerId)?.LatencyMs is { } selfMs
                        ? $"本机当前在线（延迟 {selfMs:F0}ms）"
                        : "本机当前在线";
                }
                ImGui.TextColored(selfColor, "●");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(selfTooltip);
            }
            else if (isHostRow)
            {
                var hostUnavailable = !mp.IsConnected || mp.IsRadminRequiredAndOffline || mp.IsHostStale;
                PartyPanelWindow.DrawHostStatusDot(hostUnavailable, mp.SecondsSinceHostMessage);
            }
            else
            {
                PartyPanelWindow.DrawStatusDot(mp.GetPeerStatus(peerId), mp.IsPeerStale(peerId));
            }

            ImGui.SameLine();

            var role = mp.Session.RoleOf(peerId);
            var label = mp.Session.NameOf(peerId)
                        + (isHostRow ? " (房主)" : "")
                        + (isMe ? " (我)" : "")
                        + (role is { } seat ? $" [{SettingsGrid.RoleLabel(seat)}]" : "");
            var mismatched = !isMe && mp.IsVersionMismatched(peerId);
            var stale = !isMe && (isHostRow ? (!mp.IsConnected || mp.IsRadminRequiredAndOffline || mp.IsHostStale) : mp.IsPeerStale(peerId));

            if (mismatched) ImGui.TextColored(WarnColor, $"{label} ⚠");
            else if (stale) ImGui.TextColored(BadColor, label);
            else ImGui.TextUnformatted(label);

            if (mismatched && ImGui.IsItemHovered())
                PartyPanelWindow.DrawVersionMismatchTooltip(mp, peerId);

            if (!isHostRow && !stale && mp.GetPeerStatus(peerId)?.LatencyMs is { } pingMs)
            {
                ImGui.SameLine();
                var pingColor = pingMs < 100f ? MutedColor : pingMs <= 300f ? WarnColor : BadColor;
                ImGui.TextColored(pingColor, $"{pingMs:F0}ms");
            }

            ImGui.PopID();
        }
    }

    private void DrawTransportSelectView(RadminStatus radmin, float scale)
    {
        ImGui.TextUnformatted("选择联机方式");

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        var buttonSize = new Vector2(168f * scale, 36f * scale);
        MainWindow.PushSemanticColors(MainWindow.StartColor);
        if (ImGui.Button("使用 EasyTier 联机###mp-select-easytier", buttonSize))
        {
            transportPage = TransportPage.EasyTier;
            lobbyView = LobbyView.Home;
            mp.EasyTierError = null;
        }
        MainWindow.PopSemanticColors();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("直接通过房间码进行联机");

        ImGui.SameLine();

        if (ImGui.Button("使用 Radmin 联机###mp-select-radmin", buttonSize))
        {
            transportPage = TransportPage.Radmin;
            lobbyView = LobbyView.Home;
            embeddedError = null;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("通过外置RadminVPN组成虚拟局域网后进行联机");

        ImGui.Spacing();
        ImGui.TextDisabled("EasyTier：输入房间码直连 · ");
        ImGui.SameLine(0f, 0f);
        if (mp.EasyTierBinary.State == EasyTierDownloadState.Downloading)
            ImGui.TextColored(WarnColor, "下载中");
        else if (mp.EasyTierBinary.IsReady)
            ImGui.TextColored(GoodColor, "已就绪");
        else
            ImGui.TextColored(MutedColor, "首次使用自动下载");

        ImGui.TextDisabled("Radmin：需额外自行安装RadminVPN · ");
        ImGui.SameLine(0f, 0f);
        switch (radmin.Kind)
        {
            case RadminStatusKind.Ready:
                ImGui.TextColored(GoodColor, "已上线");
                break;
            case RadminStatusKind.NotRunning:
                ImGui.TextColored(BadColor, "未检测到");
                break;
            default:
                ImGui.TextColored(MutedColor, "已离线");
                break;
        }

        if (mp.SessionEndReason is { } endReason)
        {
            ImGui.Spacing();
            ImGui.TextColored(WarnColor, endReason);
        }
    }

    private void DrawEasyTierLobbyTab(float scale)
    {
        if (lobbyView == LobbyView.Home)
        {
            if (ImGui.SmallButton("‹ 返回##mp_et_back_select"))
            {
                mp.CancelEasyTierStartup();
                mp.EasyTierError = null;
                transportPage = TransportPage.Select;
                return;
            }
            ImGui.SameLine();
            ImGui.TextUnformatted("EasyTier 联机");
            ImGui.Spacing();
        }

        var dlState = mp.EasyTierBinary.State;
        if (dlState == EasyTierDownloadState.Downloading)
        {
            var totalBytes = mp.EasyTierBinary.TotalBytes;
            var dlBytes = mp.EasyTierBinary.DownloadedBytes;
            var pct = totalBytes > 0 ? (int)MathF.Round(mp.EasyTierBinary.Progress * 100f) : 0;
            var dlMb = dlBytes / (1024f * 1024f);
            var totalMb = (totalBytes > 0 ? totalBytes : EasyTierDownloader.ExpectedLiteZipBytes) / (1024f * 1024f);
            ImGui.TextColored(WarnColor, $"● 正在下载 EasyTier 组件... {pct}% ({dlMb:F1} / {totalMb:F1} MB)");
            ImGui.ProgressBar(mp.EasyTierBinary.Progress, new Vector2(220f * scale, 12f * scale), string.Empty);
            ImGui.SameLine();
            if (ImGui.SmallButton("取消##mp_et_cancel_dl"))
                mp.CancelEasyTierStartup();
        }
        else if (dlState == EasyTierDownloadState.Verifying)
        {
            ImGui.TextColored(WarnColor, "● 正在校验 EasyTier 组件...");
        }
        else if (mp.IsEasyTierBusy)
        {
            ImGui.TextColored(WarnColor, $"● {mp.EasyTierStatusMessage ?? "正在建立 EasyTier 通道..."}");
            ImGui.SameLine();
            if (ImGui.SmallButton("取消##mp_et_cancel_start"))
                mp.CancelEasyTierStartup();
        }
        else if (mp.EasyTierBinary.IsReady)
        {
            ImGui.TextColored(GoodColor, "● EasyTier 已就绪");
            ImGui.SameLine();
            if (ImGui.SmallButton("更新##mp_et_update"))
                mp.UpdateEasyTierComponent();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"重新下载并校验当前版本 EasyTier 组件（{EasyTierDownloader.Version}）。");
            ImGui.SameLine();
            if (ImGui.SmallButton("卸载##mp_et_uninstall"))
                mp.UninstallEasyTierComponent();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("删除本地下载的 EasyTier 组件文件，下次使用时可自动重新下载。");
        }
        else
        {
            ImGui.TextColored(MutedColor, "● EasyTier 未下载（首次建房或加入时将自动下载，约 10 MB）");
            if (mp.EasyTierBinary.HasInstalledFiles)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("卸载##mp_et_uninstall_partial"))
                    mp.UninstallEasyTierComponent();
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("清理本地残留的 EasyTier 文件。");
            }
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        if (lobbyView == LobbyView.JoinRoom)
            DrawEasyTierJoinView(scale);
        else
            DrawEasyTierHomeView(scale);
    }

    private void DrawEasyTierHomeView(float scale)
    {
        var busy = mp.IsEasyTierBusy || mp.EasyTierBinary.IsBusy;
        var buttonSize = new Vector2(140f * scale, 32f * scale);

        ImGui.BeginDisabled(busy);
        MainWindow.PushSemanticColors(MainWindow.StartColor);
        if (ImGui.Button("创建房间###mp-et-host", buttonSize))
        {
            UseCharacterName();
            mp.HostEasyTierSession(Plugin.Config.EmbeddedRelayPort);
        }
        MainWindow.PopSemanticColors();

        ImGui.SameLine();

        if (ImGui.Button("加入房间###mp-et-open-join", buttonSize))
        {
            mp.EasyTierError = null;
            lobbyView = LobbyView.JoinRoom;
        }
        ImGui.EndDisabled();

        ImGui.Spacing();
        ImGui.TextDisabled("房主创建房间后会生成房间码，发给队友即可加入。");

        DrawEasyTierFeedback();
    }

    private void DrawEasyTierJoinView(float scale)
    {
        var busy = mp.IsEasyTierBusy || mp.EasyTierBinary.IsBusy;
        if (ImGui.SmallButton("‹ 返回##mp_et_back_join"))
        {
            mp.CancelEasyTierStartup();
            mp.EasyTierError = null;
            lobbyView = LobbyView.Home;
            return;
        }
        ImGui.SameLine();
        ImGui.TextUnformatted("加入房间");

        ImGui.Spacing();

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("房间码");
        ImGui.SameLine();
        ImGui.BeginDisabled(busy);
        ImGui.SetNextItemWidth(200f * scale);
        ImGui.InputTextWithHint("##mp_et_room_code", "输入或粘贴房主房间码", ref easyTierRoomCode, 256);
        ImGui.SameLine();
        if (ImGui.Button("粘贴##mp_et_paste"))
            easyTierRoomCode = (ImGui.GetClipboardText() ?? string.Empty).Trim();
        ImGui.SameLine();

        var hasCode = !string.IsNullOrWhiteSpace(easyTierRoomCode);
        ImGui.BeginDisabled(!hasCode);
        MainWindow.PushSemanticColors(MainWindow.StartColor);
        if (ImGui.Button("加入###mp_et_join_confirm"))
        {
            UseCharacterName();
            mp.JoinEasyTierSession(easyTierRoomCode);
        }
        MainWindow.PopSemanticColors();
        ImGui.EndDisabled();
        if (!hasCode && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("请先输入或粘贴房主提供的 EasyTier 房间码。");
        ImGui.EndDisabled();

        DrawEasyTierFeedback();
    }

    private void DrawEasyTierFeedback()
    {
        if (mp.EasyTierError is { } etErr)
        {
            ImGui.Spacing();
            ImGui.TextColored(BadColor, etErr);
        }
        else if (mp.ConnectionError is { } err)
        {
            ImGui.Spacing();
            ImGui.TextColored(BadColor, $"连接失败：{err}");
        }
        else if (mp.SessionEndReason is { } endReason)
        {
            ImGui.Spacing();
            ImGui.TextColored(WarnColor, endReason);
        }
    }

    private void DrawRadminLobbyTab(RadminStatus radmin, float scale)
    {
        if (lobbyView == LobbyView.Home)
        {
            if (ImGui.SmallButton("‹ 返回##mp_radmin_back_select"))
            {
                transportPage = TransportPage.Select;
                embeddedError = null;
                return;
            }
            ImGui.SameLine();
            ImGui.TextUnformatted("Radmin 联机");
            ImGui.Spacing();
        }

        switch (radmin.Kind)
        {
            case RadminStatusKind.Ready:
                ImGui.TextColored(GoodColor, $"● Radmin已上线 · {radmin.Ip}");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("请确认已加入同一 Radmin 网络");
                break;
            case RadminStatusKind.NotRunning:
                ImGui.TextColored(BadColor, "● 未检测到Radmin");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("请开启Radmin");
                break;
            default:
                ImGui.TextColored(MutedColor, "● Radmin已离线");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("请开启Radmin");
                break;
        }
        ImGui.SameLine();
        if (ImGui.SmallButton("Radmin官网##mp_radmin_website"))
            OpenExternalUrl("https://www.radmin-lan.cn/");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("打开 Radmin VPN 官网：https://www.radmin-lan.cn/");

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        if (lobbyView == LobbyView.JoinRoom)
            DrawJoinRoomView(radmin, scale);
        else
            DrawHomeLobbyView(radmin, scale);
    }

    private void DrawHomeLobbyView(RadminStatus radmin, float scale)
    {
        var ready = radmin.Kind == RadminStatusKind.Ready;
        const string blockedTip = "请开启Radmin";

        var buttonSize = new Vector2(140f * scale, 32f * scale);
        ImGui.BeginDisabled(!ready);
        MainWindow.PushSemanticColors(MainWindow.StartColor);
        if (ImGui.Button("创建房间###mp-host-embedded", buttonSize))
        {
            var latest = RefreshRadminStatus(force: true);
            if (latest.Kind != RadminStatusKind.Ready)
            {
                embeddedError = latest.Kind == RadminStatusKind.NotRunning
                    ? "请先启动 Radmin 并上线后再创建房间。"
                    : "检测到 Radmin 当前已离线，请先在 Radmin 内上线。";
            }
            else
            {
                UseCharacterName();
                embeddedError = mp.HostEmbeddedSession(Plugin.Config.EmbeddedRelayPort);
            }
        }
        MainWindow.PopSemanticColors();
        ImGui.EndDisabled();
        if (!ready && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(blockedTip);

        ImGui.SameLine();

        ImGui.BeginDisabled(!ready);
        if (ImGui.Button("加入房间###mp-open-join", buttonSize))
        {
            embeddedError = null;
            lobbyView = LobbyView.JoinRoom;
            mp.LanDiscovery.EnsureListening();
            mp.LanDiscovery.SendProbe();
            lastAutoProbeTickMs = Environment.TickCount64;
        }
        ImGui.EndDisabled();
        if (!ready && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(blockedTip);

        if (embeddedError != null)
        {
            ImGui.Spacing();
            ImGui.TextColored(BadColor, embeddedError);
        }
        else if (mp.ConnectionError is { } err)
        {
            ImGui.Spacing();
            ImGui.TextColored(BadColor, $"连接失败：{err}");
        }
        else if (mp.SessionEndReason is { } endReason)
        {
            ImGui.Spacing();
            ImGui.TextColored(WarnColor, endReason);
        }
    }

    private void DrawJoinRoomView(RadminStatus radmin, float scale)
    {
        mp.LanDiscovery.EnsureListening();

        if (ImGui.SmallButton("‹ 返回##mp_back_join"))
        {
            lobbyView = LobbyView.Home;
            return;
        }
        ImGui.SameLine();
        ImGui.TextUnformatted("加入房间");

        ImGui.Spacing();

        if (radmin.Kind != RadminStatusKind.Ready)
        {
            ImGui.TextColored(MutedColor, "Radmin 当前未在线，请先开启 Radmin 后再搜索房间。");
            return;
        }

        var now = Environment.TickCount64;
        if (now - lastAutoProbeTickMs >= AutoProbeIntervalMs)
        {
            lastAutoProbeTickMs = now;
            mp.LanDiscovery.SendProbe();
        }

        var rooms = mp.LanDiscovery.GetRooms();
        if (rooms.Count == 0)
        {
            ImGui.TextDisabled("正在搜索当前 Radmin 网络内的房间...（若未出现，请确认已与房主加入同一 Radmin 网络）");
        }
        else if (ImGui.BeginTable("##mp_lan_rooms", 3, ImGuiTableFlags.SizingFixedFit))
        {
            ImGui.TableSetupColumn("host", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("meta");
            ImGui.TableSetupColumn("action");

            foreach (var room in rooms)
            {
                var versionMatch = room.ProtocolVersion == RelayWire.Version;
                ImGui.PushID(room.RoomId);
                ImGui.TableNextRow();

                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(versionMatch ? GoodColor : WarnColor, "●");
                ImGui.SameLine();
                var title = string.IsNullOrEmpty(room.ScenarioName)
                    ? $"{room.HostName} 的房间"
                    : $"{room.HostName} 的房间 · {room.ScenarioName}";
                ImGui.TextUnformatted(title);

                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.TextDisabled($"{room.Players}/{room.MaxPlayers} 人");

                ImGui.TableNextColumn();
                ImGui.BeginDisabled(!versionMatch);
                MainWindow.PushSemanticColors(MainWindow.StartColor);
                if (ImGui.Button("加入###join_room"))
                {
                    UseCharacterName();
                    embeddedError = null;
                    mp.JoinSession($"ws://{room.Ip}:{room.Port}", EmbeddedRelay.DirectSessionCode);
                }
                MainWindow.PopSemanticColors();
                ImGui.EndDisabled();
                if (!versionMatch && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip("协议版本不一致，请统一更新插件。");

                ImGui.PopID();
            }

            ImGui.EndTable();
        }

        if (mp.ConnectionError is { } err)
        {
            ImGui.Spacing();
            ImGui.TextColored(BadColor, $"连接失败：{err}");
        }
        else if (mp.SessionEndReason is { } endReason)
        {
            ImGui.Spacing();
            ImGui.TextColored(WarnColor, endReason);
        }
    }

    private static bool IsDirectPrivateOrRadminUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url.Contains("://", StringComparison.Ordinal) ? url : $"ws://{url}", UriKind.Absolute, out var uri))
            return false;
        if (!IPAddress.TryParse(uri.Host, out var ip)) return false;
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        return b[0] == 26
            || b[0] == 10
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 172 && b[1] is >= 16 and <= 31)
            || (b[0] == 100 && b[1] is >= 64 and <= 127);
    }

    // ---- Session strip --------------------------------------------------------------------

    internal void DrawSessionStrip()
    {
        ImGui.AlignTextToFramePadding();
        DrawConnectionDot();
        ImGui.SameLine();

        var joining = !mp.IsHost && !mp.EverHeardFromHost;
        if (mp.IsHostConnecting || joining)
        {
            ImGui.TextUnformatted(mp.IsHostConnecting ? "正在创建房间..." : $"正在加入房间：{JoinProgress()}");
            if (RightAlignedStripButton("取消")) LeaveSession();
            return;
        }

        if (mp.IsHost)
        {
            ImGui.TextUnformatted("房主");
        }
        else
        {
            ImGui.TextUnformatted($"已加入 · 房主 {mp.Session.NameOf(mp.Session.HostId)}");
        }

        MainWindow.PushSemanticColors(MainWindow.StopColor);
        if (RightAlignedStripButton(mp.IsHost ? "解散房间" : "离开房间", "###leave-session")) LeaveSession();
        MainWindow.PopSemanticColors();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(mp.IsHost
                ? "为所有成员解散房间并返回单人模式。"
                : "退出房间并返回单人模式；战斗途中退出将结束全员当前对局。");
    }

    // Right-aligns a button to the current content right edge without ratcheting AlwaysAutoResize windows.
    // ImGui computes auto-fit width from DC.CursorMaxPos.X / DC.IdealMaxPos.X, so after drawing the button
    // at the right edge we restore those maxima to max(previousMax, naturalEndX).
    internal static unsafe bool DrawRightAlignedButton(string label, Vector2 size)
    {
        var window = ImGuiP.GetCurrentWindow();
        var savedCursorMaxX = !window.IsNull ? window.Handle->DC.CursorMaxPos.X : 0f;
        var savedIdealMaxX = !window.IsNull ? window.Handle->DC.IdealMaxPos.X : 0f;

        var windowPosX = ImGui.GetWindowPos().X;
        var rightX = ImGui.GetWindowContentRegionMax().X - size.X;
        var minNextX = ImGui.GetItemRectMax().X - windowPosX + ImGui.GetStyle().ItemSpacing.X;
        var naturalEndX = windowPosX + minNextX + size.X;

        ImGui.SameLine();
        if (rightX > minNextX)
            ImGui.SetCursorPosX(rightX);

        var clicked = ImGui.Button(label, size);

        if (!window.IsNull)
        {
            window.Handle->DC.CursorMaxPos.X = MathF.Max(savedCursorMaxX, naturalEndX);
            window.Handle->DC.IdealMaxPos.X = MathF.Max(savedIdealMaxX, naturalEndX);
        }
        return clicked;
    }

    // Where the join is.
    private string JoinProgress()
    {
        var step = mp.IsReconnecting ? "正在重连房主"
            : mp.IsWaitingForHost ? "等待房主响应"
            : "正在连接房主";
        return $"{step}...";
    }

    private static bool RightAlignedStripButton(string displayText, string idSuffix = "")
    {
        var width = ImGui.CalcTextSize(displayText).X + ImGui.GetStyle().FramePadding.X * 2f;
        return DrawRightAlignedButton($"{displayText}{idSuffix}", new Vector2(width, ImGui.GetFrameHeight()));
    }

    private void DrawConnectionDot()
    {
        var radmin = RefreshRadminStatus(force: false);
        Vector4 color;
        string tooltip;
        if (mp.IsConnected)
        {
            if (mp.IsRadminRequiredAndOffline)
            {
                color = BadColor;
                tooltip = mp.Embedded.IsRunning
                    ? "Radmin 已关闭或离线，队友将无法连接当前房间。"
                    : "Radmin 已关闭或离线，与房主的连接已断开。";
            }
            else if (mp.IsHostStale)
            {
                color = BadColor;
                tooltip = mp.ActiveTransport == MultiplayerTransport.EasyTier
                    ? $"长时间未收到房主响应（{mp.SecondsSinceHostMessage:F0} 秒），房主可能已掉线或 EasyTier 通道中断。"
                    : $"长时间未收到房主响应（{mp.SecondsSinceHostMessage:F0} 秒），房主可能已掉线或 Radmin 离线。";
            }
            else
            {
                var isPrivateDirect = mp.Embedded.IsRunning || IsDirectPrivateOrRadminUrl(mp.RelayUrl);
                color = (mp.IsEncrypted || isPrivateDirect) ? GoodColor : WarnColor;
                if (mp.ActiveTransport == MultiplayerTransport.EasyTier)
                {
                    tooltip = mp.IsHost
                        ? "已连接本机中继服务（通过 EasyTier 加密隧道联机）。"
                        : "已通过 EasyTier 加密隧道连接到房主。";
                }
                else if (mp.Embedded.IsRunning)
                {
                    tooltip = "已连接本机中继服务（通过 Radmin 隧道进行局域网联机）。";
                }
                else if (isPrivateDirect)
                {
                    tooltip = "已连接 Radmin / 局域网中继服务器。";
                }
                else
                {
                    tooltip = (RelayGroups.LocationOf(mp.RelayUrl) is { } location ? $"已连接位于 {location} 的服务器" : "已连接中继服务器")
                              + (mp.IsEncrypted ? "（WSS 加密）。"
                                 : mp.FellBackToUnencrypted ? "（未加密，该服务器不支持 wss://）。"
                                 : "（未加密）。");
                }
                if (!mp.SupportsCompression) tooltip += "\n该服务器未启用消息压缩。";
            }
        }
        else if (mp.IsReconnecting)
        {
            color = WarnColor;
            tooltip = $"正在重连中继服务器...（第 {mp.ReconnectAttempt} 次）";
        }
        else if (mp.IsHostConnecting || (!mp.IsHost && !mp.EverHeardFromHost))
        {
            color = MutedColor;
            tooltip = "正在连接...";
        }
        else
        {
            color = BadColor;
            tooltip = "未连接到中继服务器。";
        }
        if (!mp.IsConnected && mp.ConnectionError is { } err) tooltip += $"\n最近错误：{err}";

        ImGui.TextColored(color, "●");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tooltip);
    }

    internal void LeaveSession()
    {
        mp.LeaveSession();
        // Leave() assumes a zone was entered.
        if (Plugin.Game.World.Map.IsInInstance || ZoneControl.Current?.IsActive == true)
            Plugin.Game.Leave();
    }

    // ---- Start ----------------------------------------------------------------------------

    internal void DrawStartButton(Vector2 size, ScenarioSelection? selection)
        => DrawStartButtonCore(size, StartBlockedReason(selection), () => mp.StartScenario(selection));

    internal void DrawChainStartButton(Vector2 size, UmadEncounterChain chain)
        => DrawStartButtonCore(size, StartBlockedReasonForChain(chain), () => mp.StartChain(chain, chain.StartPhaseIndex));

    private void DrawStartButtonCore(Vector2 size, string? blocked, Action onStart)
    {
        if (!mp.IsHost)
        {
            ImGui.BeginDisabled();
            ImGui.Button("等待房主开始###start", size);
            ImGui.EndDisabled();
            return;
        }

        ImGui.BeginDisabled(blocked != null);
        MainWindow.PushSemanticColors(MainWindow.StartColor);
        var label = mp.IsReadyCheckActive ? "准备确认中..."
            : mp.IsStartCheckPending ? "检查就绪状态..."
            : mp.StartWaitingOn != null ? "等待状态稳定..."
            : "开始";
        if (ImGui.Button($"{label}###start", size))
            onStart();
        MainWindow.PopSemanticColors();
        ImGui.EndDisabled();
        if (blocked != null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(blocked);
    }

    // Warnings and errors, between the session strip and Start.
    internal void DrawSessionMessages(ScenarioSelection? selection, UmadEncounterChain? chain = null, bool showStartBlocked = true)
    {
        if (mp.IsRadminRequiredAndOffline)
            ImGui.TextColored(BadColor, mp.Embedded.IsRunning
                ? "⚠ 检测到 Radmin 已关闭或离线，队友将无法连接当前房间！"
                : "⚠ 检测到 Radmin 已关闭或离线，当前房间连接已断开！");

        if (mp.IsHostConnecting) return;
        if (!mp.IsHost && !mp.EverHeardFromHost)
        {
            if (mp.ConnectionError is { } joinError) ImGui.TextColored(WarnColor, $"上次尝试：{joinError}");
            return;
        }

        if (!mp.IsConnected)
        {
            ImGui.TextColored(mp.IsReconnecting ? WarnColor : BadColor, mp.IsReconnecting
                ? $"⚠ 正在重连中继服务器...（第 {mp.ReconnectAttempt} 次）"
                : "⚠ 未连接到中继服务器。");
            if (mp.ConnectionError is { } err) ImGui.TextColored(BadColor, $"最近错误：{err}");
        }
        else if (mp.IsHostStale && !mp.IsRadminRequiredAndOffline)
        {
            ImGui.TextColored(BadColor, mp.ActiveTransport == MultiplayerTransport.EasyTier
                ? $"⚠ 长时间未收到房主响应（{mp.SecondsSinceHostMessage:F0} 秒），房主可能已掉线或 EasyTier 通道中断！"
                : $"⚠ 长时间未收到房主响应（{mp.SecondsSinceHostMessage:F0} 秒），房主可能已掉线或 Radmin 离线！");
        }

        // Shown with both checksums rather than as a silently rejected Claim.
        if (!mp.IsHost && mp.IsVersionMismatched(mp.Session.HostId))
        {
            var hostBuild = mp.Session.Builds.GetValueOrDefault(mp.Session.HostId);
            ImGui.TextColored(WarnColor, "⚠ 与房主的 UmadLab 版本不一致，请先更新后再入座。");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"你的版本：{PluginBuildInfo.Version} ({PluginBuildInfo.ShortChecksum})\n房主版本：{hostBuild?.Version ?? "?"} ({hostBuild?.ShortChecksum ?? "?"})");
        }

        if (mp.IsHost)
        {
            if (mp.IsStartCheckPending)
                ImGui.TextColored(CodeColor, "正在检查全员就绪状态...");
            else if (mp.StartWaitingOn is { } waitingOn)
                ImGui.TextColored(CodeColor, $"等待 {waitingOn} 状态稳定...");
            else if (mp.StartCheckFailureReason is { } startFail)
                ImGui.TextColored(BadColor, startFail);
            else if (showStartBlocked
                     && mp.IsConnected
                     && !mp.IsRadminRequiredAndOffline
                     && (chain != null ? StartBlockedReasonForChain(chain) : StartBlockedReason(selection)) is { } blocked
                     && !mp.Session.Started)
                ImGui.TextColored(WarnColor, $"⚠ {blocked}");
            else if (OwnStartRefusal() is { } own)
                ImGui.TextColored(WarnColor, own);
            else if (mp.RunEndReason is { } runEnd)
                ImGui.TextColored(WarnColor, $"上次对局已结束：{runEnd}");
        }
        else if (OwnStartRefusal() is { } own)
        {
            ImGui.TextColored(WarnColor, own);
        }
        else if (mp.RunEndReason is { } runEnd)
        {
            ImGui.TextColored(WarnColor, $"上次对局已结束：{runEnd}");
        }
    }

    // What keeps this client out of a run, shown before anyone presses Start; a settle passes by itself.
    private string? OwnStartRefusal()
        => mp.IsConnected && !mp.Session.Started && ZoneControl.StartBlockedReason(out var settling) is { } blocked && settling == null
            ? $"⚠ 当前无法开始：{blocked}。"
            : null;

    private string? StartBlockedReason(ScenarioSelection? selection)
    {
        if (CommonStartBlockedReason() is { } common) return common;
        if (selection is not { Scenario: { SupportsMultiplayer: true } scenario })
            return "请选择一个支持联机的场景（当前场景暂未适配联机）。";
        if (selection.Strat is null) return "当前场景/区服暂无可用打法。";
        var conflicts = scenario.SettingsConflicts;
        if (conflicts.Count > 0)
            return $"存在冲突的机制设置：\n{string.Join("\n", conflicts)}";
        return null;
    }

    private string? StartBlockedReasonForChain(UmadEncounterChain chain)
    {
        if (CommonStartBlockedReason() is { } common) return common;
        var phaseIdx = Math.Clamp(chain.StartPhaseIndex, 0, UmadEncounterChain.Stages.Length - 1);
        if (chain.ResolveScenario(phaseIdx) == null)
            return $"未找到起始阶段 {UmadEncounterChain.Stages[phaseIdx].Label}。";
        return null;
    }

    private string? CommonStartBlockedReason()
    {
        if (!mp.IsConnected) return "尚未连接到中继服务器。";
        if (mp.IsRadminRequiredAndOffline) return "Radmin 已关闭或离线，请先重新上线后再开始。";
        if (mp.IsReadyCheckActive) return "正在等待全员准备确认...";
        if (mp.Session.Names.Keys.Any(mp.IsVersionMismatched))
            return "有成员的插件版本不一致，开始前全员需保持一致。";
        return null;
    }

    // ---- Scenario settings ----------------------------------------------------------------

    // The host edits the scenario as in solo play; everyone else sees what the host forced.
    // Speed is deliberately absent: a session always runs at 1x.
    internal void DrawScenarioSettings(IScenario scenario)
    {
        if (!mp.IsHost)
        {
            ImGui.TextDisabled("联机模式已启动，请等待房主设置");
            return;
        }
        if (!scenario.SupportsMultiplayer)
        {
            ImGui.TextDisabled("该场景暂不支持联机。");
            return;
        }
        ImGui.BeginGroup();
        ImGui.BeginDisabled(mp.Session.Started);
        scenario.DrawSettings();
        ImGui.EndDisabled();
        ImGui.EndGroup();
        if (mp.Session.Started && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(LockedWhileRunning);
        DrawAssignMechanicsButton(scenario, mp.Session.Started, LockedWhileRunning);
        scenario.DrawMultiplayerSettings();
    }

    private const string MechanicsPopupId = "Mechanics###AnoMechAssignMechanics";

    // The mechanic a given player carries (a number, an Accretion, a tether) is a different
    // question from the fight-wide rolls, so it gets its own dialog.
    private static void OpenExternalUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            DiagnosticLog.Warn($"[MultiplayerUi] Failed to open URL {url}: {ex.Message}");
        }
    }

    private static void DrawAssignMechanicsButton(IScenario scenario, bool locked, string lockedReason)
    {
        if (!scenario.HasPerPlayerSettings) return;
        ImGui.BeginDisabled(locked);
        if (ImGui.Button("分配玩家专属机制")) ImGui.OpenPopup(MechanicsPopupId);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(locked
                ? lockedReason
                : $"为 {scenario.Name} 中的每位玩家分配机制，未指定的位置将按随机分配。");

        if (!ImGui.BeginPopup(MechanicsPopupId)) return;
        ImGui.TextUnformatted($"{scenario.Name}：玩家专属机制");
        ImGui.TextDisabled(PerRole.SeatsActive
            ? "选择职能位置并指定该玩家收到的机制；保留“随机”将由战斗随机分配。"
            : "仅设置自身职能；保留“随机”将由战斗随机分配。");
        ImGui.Separator();
        scenario.DrawPerPlayerSettings();
        ImGui.Separator();
        if (ImGui.Button("完成")) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }
}
