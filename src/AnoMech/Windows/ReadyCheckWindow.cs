using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using AnoMech.Core.Game.Party;
using AnoMech.Multiplayer;
using AnoMech.Scenarios;
using AnoMech.Scenarios.Umad.FullEncounter;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using static AnoMech.Windows.MultiplayerUi;

namespace AnoMech.Windows;

internal sealed class ReadyCheckWindow : Window
{
    private static readonly Vector4 EmptySeatColor = new(0.20f, 0.22f, 0.26f, 0.92f);
    private static readonly Vector4 MineSeatColor = new(0.24f, 0.44f, 0.68f, 0.92f);
    private static readonly Vector4 OccupiedSeatColor = new(0.32f, 0.30f, 0.22f, 0.92f);
    private static readonly Vector4 NeutralButtonColor = new(0.32f, 0.34f, 0.38f, 0.92f);

    private readonly MultiplayerManager mp;
    private int lastOpenedSequence = -1;
    private bool recenterOnOpen;

    internal ReadyCheckWindow(MultiplayerManager mp)
        : base("准备确认###UmadReadyCheck")
    {
        this.mp = mp;
        Flags = ImGuiWindowFlags.AlwaysAutoResize
            | ImGuiWindowFlags.NoCollapse
            | ImGuiWindowFlags.NoSavedSettings;
        ShowCloseButton = false;
        RespectCloseHotkey = false;
    }

    public override void PreOpenCheck()
    {
        var open = mp.InSession && mp.IsConnected && !mp.IsRadminRequiredAndOffline && mp.IsReadyCheckActive && !mp.Session.Started;
        IsOpen = open;
        if (!open)
        {
            lastOpenedSequence = -1;
            recenterOnOpen = false;
            return;
        }

        var seq = mp.Session.ReadyCheck?.Sequence ?? 0;
        if (seq != lastOpenedSequence)
        {
            lastOpenedSequence = seq;
            recenterOnOpen = true;
            BringToFront();
        }
    }

    public override void PreDraw()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowTitleAlign, new Vector2(0f, 0.5f));
        if (recenterOnOpen)
        {
            recenterOnOpen = false;
            var center = ImGui.GetMainViewport().GetCenter();
            ImGui.SetNextWindowPos(center, ImGuiCond.Always, new Vector2(0.5f, 0.5f));
        }
    }

    public override void PostDraw() => ImGui.PopStyleVar();

    public override void Draw()
    {
        if (mp.Session.ReadyCheck is not { Active: true } rc) return;

        var scale = ImGuiHelpers.GlobalScale;
        DrawScenarioHeader();
        DrawSwapRequests(rc.PendingSwaps);
        ImGui.Spacing();
        DrawSeatGrid(scale);
        DrawUnseatedWarning();
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        DrawFooterActions(rc, scale);
    }

    private void DrawScenarioHeader()
    {
        string scenarioLabel;
        if (mp.Session.ChainMode)
        {
            var stageIdx = Math.Clamp(mp.Session.ChainStartPhase, 0, UmadEncounterChain.Stages.Length - 1);
            var stageText = UmadEncounterChain.Stages[stageIdx].Label;
            scenarioLabel = $"绝妖星乱舞 — 串联器（起始：{stageText}）";
        }
        else
        {
            var scenario = mp.TryResolveScenario();
            scenarioLabel = scenario != null
                ? $"{scenario.Phase.Zone.Name} — {MainWindow.FormatScenarioLabel(scenario)}"
                : "未选择场景";
        }

        ImGui.TextUnformatted($"当前阶段：{scenarioLabel}");

        var settings = mp.Session.ScenarioSettings;
        if (settings.Count == 0)
        {
            ImGui.TextDisabled("阶段设置：默认 / 全随机");
        }
        else
        {
            ImGui.TextDisabled("关键设置：");
            foreach (var line in settings)
                ImGui.BulletText(line);
        }
    }

    private void DrawSwapRequests(IReadOnlyList<SwapRequestState>? swaps)
    {
        if (swaps is not { Count: > 0 }) return;

        var incoming = swaps.Where(s => s.ToPeerId == mp.MyPeerId).ToList();
        var outgoing = swaps.Where(s => s.FromPeerId == mp.MyPeerId).ToList();
        if (incoming.Count == 0 && outgoing.Count == 0) return;

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        foreach (var req in incoming)
        {
            var fromName = mp.Session.NameOf(req.FromPeerId);
            var toLabel = SettingsGrid.RoleLabel(req.ToRole);
            var text = req.FromRole is { } fr
                ? $"{fromName} 请求与你互换位置（{SettingsGrid.RoleLabel(fr)} ⇄ {toLabel}）"
                : $"{fromName} 请求接替你的 {toLabel} 位置";

            ImGui.PushID(req.RequestId.ToString());
            ImGui.TextColored(WarnColor, text);
            ImGui.SameLine();
            MainWindow.PushSemanticColors(MainWindow.StartColor);
            if (ImGui.SmallButton("同意###rc-swap-accept"))
                mp.RespondSwapRequest(req.RequestId, true);
            MainWindow.PopSemanticColors();
            ImGui.SameLine();
            MainWindow.PushSemanticColors(MainWindow.StopColor);
            if (ImGui.SmallButton("拒绝###rc-swap-decline"))
                mp.RespondSwapRequest(req.RequestId, false);
            MainWindow.PopSemanticColors();
            ImGui.PopID();
        }

        foreach (var req in outgoing)
        {
            var toName = mp.Session.NameOf(req.ToPeerId);
            var toLabel = SettingsGrid.RoleLabel(req.ToRole);
            ImGui.PushID(req.RequestId.ToString());
            ImGui.TextDisabled($"已向 {toName} 发送换位请求（{toLabel}），等待确认...");
            ImGui.SameLine();
            if (ImGui.SmallButton("取消请求###rc-swap-cancel"))
                mp.RespondSwapRequest(req.RequestId, false);
            ImGui.PopID();
        }
    }

    private void DrawSeatGrid(float scale)
    {
        var seatSize = new Vector2(124f * scale, 54f * scale);
        var hostMismatch = !mp.IsHost && mp.IsVersionMismatched(mp.Session.HostId);

        for (var row = 0; row < 2; row++)
        {
            for (var col = 0; col < 4; col++)
            {
                if (col > 0) ImGui.SameLine();
                var role = (PartyRole)(row * 4 + col);
                var roleLabel = SettingsGrid.RoleLabel(role);
                var occupied = mp.Session.ClaimedBy.TryGetValue(role, out var holder);
                var isMine = occupied && holder == mp.MyPeerId;
                var isReady = occupied && mp.IsPeerReady(holder);

                var color = !occupied
                    ? EmptySeatColor
                    : isReady
                        ? MainWindow.StartColor
                        : isMine
                            ? MineSeatColor
                            : OccupiedSeatColor;

                var label = occupied
                    ? $"{roleLabel} · {mp.Session.NameOf(holder)}{(isMine ? " (我)" : "")}\n{(isReady ? "✓ 已就绪" : "未就绪")}###rc-seat-{(int)role}"
                    : $"{roleLabel}\n空位###rc-seat-{(int)role}";

                var disabled = (!occupied && hostMismatch) || isMine;
                ImGui.BeginDisabled(disabled);
                MainWindow.PushSemanticColors(color);
                var clicked = ImGui.Button(label, seatSize);
                MainWindow.PopSemanticColors();
                ImGui.EndDisabled();

                if (clicked)
                {
                    if (!occupied) mp.ClaimRole(role);
                    else if (!isMine) mp.RequestSwapRole(role);
                }

                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                {
                    if (isMine)
                        ImGui.SetTooltip("你当前已占用该位置；点击空位可直接切换，点击队友位置可申请换位。");
                    else if (!occupied)
                        ImGui.SetTooltip(hostMismatch ? "插件版本与房主不一致，无法选位。" : $"点击占用 {roleLabel} 位置");
                    else
                        ImGui.SetTooltip($"点击向 {mp.Session.NameOf(holder)} 申请交换至 {roleLabel}");
                }
            }
        }
    }

    private void DrawUnseatedWarning()
    {
        var seated = mp.Session.ClaimedBy.Values.ToHashSet();
        var unseated = mp.Session.Names.Keys.Where(id => !seated.Contains(id)).ToList();
        if (unseated.Count == 0) return;

        ImGui.Spacing();
        ImGui.TextColored(WarnColor, $"尚未选位：{string.Join("、", unseated.Select(mp.Session.NameOf))}");
    }

    private void DrawFooterActions(ReadyCheckState rc, float scale)
    {
        var readyCount = mp.Session.Names.Keys.Count(id => mp.Session.RoleOf(id) != null && rc.ReadyPeers.Contains(id));
        var totalCount = mp.Session.Names.Count;
        var buttonSize = new Vector2(128f * scale, 30f * scale);
        var cancelSize = new Vector2(76f * scale, 30f * scale);

        if (mp.ReadyCountdownDisplay is { } remaining)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(GoodColor, $"全员已就绪！{MathF.Max(0f, remaining):F1}s 后自动进图...");
            MainWindow.PushSemanticColors(MainWindow.StopColor);
            if (MultiplayerUi.DrawRightAlignedButton("取消###rc-cancel-cd", cancelSize))
                mp.CancelReadyCountdown();
            MainWindow.PopSemanticColors();
            return;
        }

        var mySeated = mp.MyClaimedRole != null;
        var myReady = mySeated && rc.ReadyPeers.Contains(mp.MyPeerId);
        var hostMismatch = !mp.IsHost && mp.IsVersionMismatched(mp.Session.HostId);

        if (!mySeated)
        {
            ImGui.BeginDisabled();
            ImGui.Button("请先选择位置###rc-ready-btn", buttonSize);
            ImGui.EndDisabled();
        }
        else if (myReady)
        {
            MainWindow.PushSemanticColors(NeutralButtonColor);
            if (ImGui.Button("取消准备###rc-ready-btn", buttonSize))
                mp.SetReady(false);
            MainWindow.PopSemanticColors();
        }
        else
        {
            ImGui.BeginDisabled(hostMismatch);
            MainWindow.PushSemanticColors(MainWindow.StartColor);
            if (ImGui.Button("准备就绪###rc-ready-btn", buttonSize))
                mp.SetReady(true);
            MainWindow.PopSemanticColors();
            ImGui.EndDisabled();
        }

        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled($"已就绪 {readyCount}/{totalCount}");

        if (mp.IsHost)
        {
            MainWindow.PushSemanticColors(MainWindow.StopColor);
            if (MultiplayerUi.DrawRightAlignedButton("取消###rc-host-cancel", cancelSize))
                mp.CancelReadyCheck();
            MainWindow.PopSemanticColors();
        }
    }
}
