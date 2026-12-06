using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using AnoMech.Core.Game.Party;
using AnoMech.Multiplayer;
using AnoMech.Scenarios;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using static AnoMech.Windows.MultiplayerUi;

namespace AnoMech.Windows;

// Seats for a multiplayer session, docked to the main window's right edge.
internal sealed unsafe class PartyPanelWindow : Window
{
    private readonly MainWindow mainWindow;
    private readonly MultiplayerManager mp;

    internal PartyPanelWindow(MainWindow mainWindow, MultiplayerManager mp)
        : base("###AnoMechPartyPanel")
    {
        this.mainWindow = mainWindow;
        this.mp = mp;
        Flags = ImGuiWindowFlags.NoTitleBar
            | ImGuiWindowFlags.NoResize
            | ImGuiWindowFlags.NoMove
            | ImGuiWindowFlags.NoCollapse
            | ImGuiWindowFlags.NoSavedSettings
            | ImGuiWindowFlags.NoFocusOnAppearing
            | ImGuiWindowFlags.NoNavFocus
            | ImGuiWindowFlags.AlwaysAutoResize;
        RespectCloseHotkey = false;
        ShowCloseButton = false;
        DisableWindowSounds = true;
    }

    public override void PreOpenCheck()
    {
        IsOpen = mp.InSession && mainWindow.IsOpen && !mainWindow.IsActuallyCollapsed;
    }

    public override void PreDraw()
    {
        var background = *ImGui.GetStyleColorVec4(ImGuiCol.WindowBg);
        var panelBackground = Vector4.Lerp(background, *ImGui.GetStyleColorVec4(ImGuiCol.Header), 0.10f);
        panelBackground.W = background.W;
        ImGui.PushStyleColor(ImGuiCol.WindowBg, panelBackground);

        var anchor = mainWindow.RightPanelAnchor;
        Position = new Vector2(anchor.X - ImGui.GetStyle().WindowBorderSize, anchor.Y);
        PositionCondition = ImGuiCond.Always;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(220f, mainWindow.ScenarioPanelHeight / ImGuiHelpers.GlobalScale),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    public override void PostDraw() => ImGui.PopStyleColor();

    public override void Draw()
    {
        ImGui.TextUnformatted($"小队 ({mp.Session.ClaimedBy.Count}/8)");
        ImGui.Separator();
        DrawSeats();
        DrawLobby();

#if DEBUG
        ImGui.Separator();
        // Locked once Started: the choreography only makes sense replayed from a fresh Start.
        var botControlled = mp.DebugBotControlled;
        ImGui.BeginDisabled(mp.Session.Started);
        if (ImGui.Checkbox("调试：AI 代打自身", ref botControlled))
            mp.SetDebugBotControlled(botControlled);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("测试辅助 — 你的座位由本地同职能 AI 接管，仅影响本地操作，开打后锁定。");
        RelayUsageReadout.Draw(mp);
#endif
    }

    private void DrawSeats()
    {
        var myMismatchVsHost = !mp.IsHost && mp.IsVersionMismatched(mp.Session.HostId);
        if (!ImGui.BeginTable("##seats", 3, ImGuiTableFlags.SizingFixedFit)) return;
        ImGui.TableSetupColumn("role");
        ImGui.TableSetupColumn("name", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("action");
        for (var i = 0; i < 8; i++)
        {
            var role = (PartyRole)i;
            var claimed = mp.Session.ClaimedBy.TryGetValue(role, out var peerId);
            var mine = claimed && peerId == mp.MyPeerId;
            ImGui.PushID(i);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(SettingsGrid.RoleLabel(role));

            ImGui.TableNextColumn();
            if (!claimed) ImGui.TextColored(MutedColor, "AI 替补");
            else if (mine)
            {
                ImGui.TextUnformatted($"{mp.Session.NameOf(peerId)} (我)");
                if (mp.IsReadyCheckActive && mp.IsPeerReady(peerId))
                {
                    ImGui.SameLine();
                    ImGui.TextColored(GoodColor, "✓");
                }
            }
            else DrawPeerName(peerId);

            ImGui.TableNextColumn();
            if (mine)
            {
                ImGui.BeginDisabled(mp.Session.Started);
                if (SeatButton("离座")) mp.ReleaseRole();
                ImGui.EndDisabled();
            }
            else if (!claimed)
            {
                ImGui.BeginDisabled(mp.Session.Started || myMismatchVsHost);
                if (SeatButton("入座")) mp.ClaimRole(role);
                ImGui.EndDisabled();
            }
            else if (mp.IsHost)
            {
                DrawPeerMenu(peerId, role);
            }
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    // Names has everyone who said Hello, seated or not.
    private void DrawLobby()
    {
        var unseated = mp.Session.Names.Keys
            .Where(id => id != mp.MyPeerId && !mp.Session.ClaimedBy.ContainsValue(id))
            .ToList();
        if (unseated.Count == 0) return;
        ImGui.Spacing();
        ImGui.TextDisabled("未入座成员");
        foreach (var id in unseated)
        {
            ImGui.PushID(id.ToString());
            ImGui.Bullet();
            ImGui.SameLine();
            DrawPeerName(id);
            if (mp.IsHost)
            {
                ImGui.SameLine();
                DrawPeerMenu(id, null);
            }
            ImGui.PopID();
        }
    }

    private void DrawPeerName(Guid peerId)
    {
        var isHostRow = peerId == mp.Session.HostId;
        var stale = isHostRow ? !mp.IsConnected : mp.IsPeerStale(peerId);
        if (isHostRow) DrawHostStatusDot(stale, mp.SecondsSinceHostMessage);
        else DrawStatusDot(mp.GetPeerStatus(peerId), stale);
        ImGui.SameLine();

        var mismatched = mp.IsVersionMismatched(peerId);
        var name = mp.Session.NameOf(peerId) + (isHostRow ? " (房主)" : "");
        if (mismatched) ImGui.TextColored(WarnColor, $"{name} ⚠");
        else if (stale) ImGui.TextColored(BadColor, name);
        else ImGui.TextUnformatted(name);
        if (mp.IsReadyCheckActive && mp.IsPeerReady(peerId))
        {
            ImGui.SameLine();
            ImGui.TextColored(GoodColor, "✓");
        }
        if (mismatched && ImGui.IsItemHovered())
            DrawVersionMismatchTooltip(mp, peerId);
    }

    internal static void DrawVersionMismatchTooltip(MultiplayerManager mp, Guid peerId)
    {
        var theirs = mp.Session.Builds.GetValueOrDefault(peerId);
        ImGui.SetTooltip($"与你的插件版本不一致，开始前所有成员需保持版本一致。\n你的版本：{PluginBuildInfo.Version} ({PluginBuildInfo.ShortChecksum})\n对方版本：{theirs?.Version ?? "?"} ({theirs?.ShortChecksum ?? "?"})");
    }

    // SmallButton sized to the widest seat action, so the column lines up.
    private static bool SeatButton(string label)
    {
        var padX = ImGui.GetStyle().FramePadding.X;
        var width = MathF.Max(ImGui.CalcTextSize("离座").X, ImGui.CalcTextSize("入座").X) + padX * 2;
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(padX, 0f));
        var clicked = ImGui.Button(label, new Vector2(width, 0f));
        ImGui.PopStyleVar();
        return clicked;
    }

    private void DrawPeerMenu(Guid peerId, PartyRole? seat)
    {
        if (SeatButton("...")) ImGui.OpenPopup("##peermenu");
        if (!ImGui.BeginPopup("##peermenu")) return;
        ImGui.TextDisabled(mp.Session.NameOf(peerId));
        ImGui.BeginDisabled(mp.Session.Started);
        if (ImGui.BeginMenu("移至座位"))
        {
            for (var i = 0; i < 8; i++)
            {
                var role = (PartyRole)i;
                var label = SettingsGrid.RoleLabel(role)
                            + (mp.Session.ClaimedBy.TryGetValue(role, out var holder) && holder != peerId ? $" ({mp.Session.NameOf(holder)})" : "");
                if (ImGui.MenuItem(label, "", seat == role)) mp.AssignRole(peerId, role);
            }
            ImGui.EndMenu();
        }
        if (seat != null && ImGui.MenuItem("移出座位")) mp.UnassignRole(peerId);
        ImGui.EndDisabled();
        ImGui.EndPopup();
    }

    // Time since last broadcast, not latency, so no "fair" band.
    internal static void DrawHostStatusDot(bool stale, float secondsSince)
    {
        ImGui.TextColored(stale ? BadColor : GoodColor, "●");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(stale
                ? $"已与房主断开连接（{secondsSince:F0} 秒前收到消息）。"
                : $"房主 — {secondsSince:F0} 秒前收到消息。");
    }

    // Grey for "no number yet", so the dot never reads as a suspicious 0ms.
    internal static void DrawStatusDot(PeerStatusEntry? status, bool stale)
    {
        Vector4 color;
        string tooltip;
        if (stale)
        {
            color = BadColor;
            tooltip = "长时间未收到消息，可能已断线。";
        }
        else if (status is not { } s)
        {
            color = MutedColor;
            tooltip = "已连接 — 等待状态同步...";
        }
        else if (s.LatencyMs is not { } ms)
        {
            color = MutedColor;
            tooltip = "已连接 — 正在测速...";
        }
        else
        {
            color = ms < 100f ? GoodColor : ms <= 300f ? new Vector4(0.95f, 0.85f, 0.3f, 1f) : BadColor;
            tooltip = $"延迟：{ms:F0}ms（{(ms < 100f ? "良好" : ms <= 300f ? "一般" : "较差")}）";
        }
        if (status is { } shown)
            tooltip += $"\n最近消息：{shown.SecondsSinceLastSeen:F0} 秒前";

        ImGui.TextColored(color, "●");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tooltip);
    }
}
