using System;
using System.Linq;
using AnoMech.Core;
using AnoMech.Core.Game;
using AnoMech.Scenarios;
using AnoMech.Scenarios.Umad.FullEncounter;

namespace AnoMech.Multiplayer;

public sealed partial class MultiplayerManager
{
    // ---- Chainer (P1-P5 Encounter Chain) Multiplayer Orchestration ----

    private bool mpChainActive;
    private int mpChainStageIndex = -1;
    private int mpChainPendingNext = -1;
    private float mpChainWaitRemaining;
    private bool hostChainStageTransitionPending;
    private (int StageIndex, int ScenarioIndex, string? Json, bool IsChainedFollowup, float AdvanceCooldownsSec)? pendingChainTransition;

    public bool IsChainRunning => mpChainActive || (Session.ChainMode && Session.Started);
    public bool IsChainWaitingTransition => mpChainActive && mpChainPendingNext >= 0;
    public float ChainTransitionWaitRemaining => mpChainWaitRemaining;
    public int ChainPendingNextStageIndex => mpChainPendingNext;
    public int ChainCurrentStageIndex => IsHost ? mpChainStageIndex : Session.ChainCurrentStage;

    public void PublishChainSelection(UmadEncounterChain chain)
    {
        if (!IsHost || Session.Started) return;
        var startPhase = Math.Clamp(chain.StartPhaseIndex, 0, UmadEncounterChain.Stages.Length - 1);
        var startScenario = chain.ResolveScenario(startPhase);
        var scenarioIdx = startScenario != null ? Plugin.Game.Catalog.Scenarios.ToList().IndexOf(startScenario) : -1;
        var waymarkIdx = chain.SelectedWaymark;
        var lines = ScenarioSettingsSummary.DescribeChain(chain.Settings, startPhase);

        if (Session.ChainMode
            && Session.ChainStartPhase == startPhase
            && Session.ScenarioIndex == scenarioIdx
            && Session.SelectedWaymark == waymarkIdx
            && lines.SequenceEqual(Session.ScenarioSettings))
            return;

        Session.ChainMode = true;
        Session.ChainStartPhase = startPhase;
        Session.ChainCurrentStage = -1;
        Session.ChainRestoreCheckpoint = false;
        Session.ScenarioIndex = scenarioIdx;
        Session.SelectedAi = 0;
        Session.SelectedWaymark = waymarkIdx;
        Session.ScenarioSettings = lines;
        if (IsReadyCheckActive) OnRosterOrConfigChangedDuringReadyCheck(clearAllReady: true);
        BroadcastLobbyState();
    }

    public void StartChain(UmadEncounterChain chain, int phaseIndex)
    {
        if (!IsHost || relay == null) return;
        if (!IsConnected)
        {
            DiagnosticLog.Warn("[Multiplayer] Cannot start chain: not connected to the relay.");
            return;
        }
        if (IsRadminRequiredAndOffline)
        {
            DiagnosticLog.Warn("[Multiplayer] Cannot start chain: Radmin VPN is offline.");
            return;
        }
        var clampedPhase = Math.Clamp(phaseIndex, 0, UmadEncounterChain.Stages.Length - 1);
        var stageScenario = chain.ResolveScenario(clampedPhase);
        if (stageScenario == null)
        {
            DiagnosticLog.Warn($"[Multiplayer] Cannot start chain: stage {UmadEncounterChain.Stages[clampedPhase].Label} not found.");
            return;
        }

        Session.ChainMode = true;
        Session.ChainStartPhase = clampedPhase;
        Session.ChainRestoreCheckpoint = false;
        Session.ChainCurrentStage = -1;
        Session.ScenarioSettings = ScenarioSettingsSummary.DescribeChain(chain.Settings, clampedPhase);
        StartScenario(new ScenarioSelection(stageScenario, Strat: 0, Waymark: chain.SelectedWaymark, Seed: null, RoleOverride: null));
    }

    private void PrepareChainStageBeforeInitialStart(IScenario scenario)
    {
        var startStage = Math.Clamp(Session.ChainStartPhase, 0, UmadEncounterChain.Stages.Length - 1);
        Session.ChainRestoreCheckpoint = false;
        Plugin.UmadChain.ApplyStageOverridesForMultiplayer(startStage, scenario, isChainedFollowup: false);
        Session.ScenarioSettingsJson = ScenarioSettingsSync.Serialize(scenario.SettingsOverrides);
        Session.ChainCurrentStage = startStage;
        mpChainActive = true;
        mpChainStageIndex = startStage;
        mpChainPendingNext = -1;
        mpChainWaitRemaining = 0f;
        hostChainStageTransitionPending = false;
        pendingChainTransition = null;
    }

    private void TickHostChainTransition(float deltaSeconds)
    {
        if (!IsHost || !running || !mpChainActive || mpChainPendingNext < 0) return;
        mpChainWaitRemaining -= deltaSeconds;
        if (mpChainWaitRemaining > 0f) return;

        var nextIndex = mpChainPendingNext;
        mpChainPendingNext = -1;
        mpChainWaitRemaining = 0f;
        LaunchNextMultiplayerChainStage(nextIndex);
    }

    private void OnHostGameRunFinished(bool clean)
    {
        if (!IsHost || !running || !mpChainActive || hostChainStageTransitionPending) return;
        var stageIdx = Math.Clamp(mpChainStageIndex, 0, UmadEncounterChain.Stages.Length - 1);
        if (!clean)
        {
            mpChainActive = false;
            mpChainPendingNext = -1;
            mpChainWaitRemaining = 0f;
            Session.ChainCurrentStage = -1;
            Plugin.Game.World.PrintRoleChat(null, $"[UmadChain] {UmadEncounterChain.Stages[stageIdx].Label} 未正常完成（团灭或中断），串联已暂停。");
            return;
        }

        var nextIndex = stageIdx + 1;
        if (nextIndex >= UmadEncounterChain.Stages.Length)
        {
            mpChainActive = false;
            mpChainPendingNext = -1;
            mpChainWaitRemaining = 0f;
            Session.ChainCurrentStage = -1;
            Plugin.Game.World.PrintRoleChat(null, "[UmadChain] 绝妖星 P1–P5 全流程已跑完！");
            return;
        }

        var extraWait = Plugin.UmadChain.GetExtraWaitSec(stageIdx);
        if (extraWait > 0.01f)
        {
            mpChainPendingNext = nextIndex;
            mpChainWaitRemaining = extraWait;
            DiagnosticLog.Info($"[UmadChain] Multiplayer P{stageIdx + 1}->P{nextIndex + 1} waiting {extraWait:F2}s.");
            return;
        }

        LaunchNextMultiplayerChainStage(nextIndex);
    }

    private void LaunchNextMultiplayerChainStage(int nextIndex)
    {
        var nextScenario = Plugin.UmadChain.ResolveScenario(nextIndex);
        if (nextScenario == null)
        {
            mpChainActive = false;
            Session.ChainCurrentStage = -1;
            Plugin.Game.World.PrintRoleChat(null, $"[UmadChain] 未找到下一阶段 {UmadEncounterChain.Stages[nextIndex].Label}，已停止串联。");
            return;
        }

        Plugin.UmadChain.ApplyStageOverridesForMultiplayer(nextIndex, nextScenario, isChainedFollowup: true);
        var nextScenarioIndex = Plugin.Game.Catalog.Scenarios.ToList().IndexOf(nextScenario);
        var nextJson = ScenarioSettingsSync.Serialize(nextScenario.SettingsOverrides);
        var advanceCd = nextIndex == 2 ? Plugin.UmadChain.GetP2ToP3SkippedCutsceneSec() : 0f;

        FlushPackets(force: true);

        Session.ScenarioIndex = nextScenarioIndex;
        Session.ScenarioSettingsJson = nextJson;
        Session.ChainCurrentStage = nextIndex;
        mpChainStageIndex = nextIndex;
        aiReplayStateSent = false;
        hostChainStageTransitionPending = true;
        pendingChainTransition = (nextIndex, nextScenarioIndex, nextJson, true, advanceCd);

        var p = new RunScenarioParams(nextScenario, new LobbyPartyProvider(this, isPeer: false), 0, Session.SelectedWaymark, NextSeed(), KeepPlayerState: true);
        Plugin.Game.StartScenario(p, OnHostChainStageResolved);
    }

    private void OnHostChainStageResolved(string? refusal)
    {
        hostChainStageTransitionPending = false;
        if (!running)
        {
            pendingChainTransition = null;
            return;
        }
        if (refusal != null)
        {
            pendingChainTransition = null;
            mpChainActive = false;
            OnHostStartResolved(refusal);
            return;
        }

        recorder?.TagSeats(Plugin.Game.World.Party);
        TagBotSeats();
        ResetVisualSyncState();
        if (pendingChainTransition is { } t)
        {
            pendingChainTransition = null;
            Plugin.UmadChain.OnMultiplayerStageStarted(t.IsChainedFollowup, t.AdvanceCooldownsSec);
            _ = Send(LobbyMessage());
            _ = Send(new ChainTransitionMessage(t.StageIndex, t.ScenarioIndex, t.Json, t.IsChainedFollowup, RestoreCheckpoint: false, t.AdvanceCooldownsSec, HostRunClock()));
            FlushPackets(force: true);
            DiagnosticLog.Info($"[UmadChain] Host transitioned to P{t.StageIndex + 1} ({UmadEncounterChain.Stages[t.StageIndex].Label}).");
        }
    }

    private void OnChainTransitionReceived(ChainTransitionMessage msg)
    {
        if (IsHost || !running || !peerEnteredInstance) return;
        Session.ScenarioIndex = msg.ScenarioIndex;
        Session.ScenarioSettingsJson = msg.ScenarioSettingsJson;
        Session.ChainCurrentStage = Math.Clamp(msg.StageIndex, 0, UmadEncounterChain.Stages.Length - 1);
        ApplyHostScenarioSettings();
        LobbyChanged?.Invoke();

        var nextScenario = TryResolveScenario();
        if (nextScenario == null)
        {
            DiagnosticLog.Warn($"[UmadChain] Peer couldn't resolve scenario index {msg.ScenarioIndex} for stage {msg.StageIndex}.");
            return;
        }

        UmadEncounterChain.SetSuppressNextCountdown(nextScenario, msg.IsChainedFollowup);
        replay?.Clear();
        StopDebugBotReplay();
        aiReplayStateSent = false;

        var p = new RunScenarioParams(nextScenario, new LobbyPartyProvider(this, isPeer: true), null, Session.SelectedWaymark, NextSeed(), KeepPlayerState: msg.IsChainedFollowup);
        peerRunParams = p;
        peerRunStartPending = true;
        var receivedAt = Time.GetTimestamp();
        if (peerNatives != null) peerNatives.HostOwnsArena = true;

        Plugin.Game.StartScenario(p, refusal =>
        {
            peerRunStartPending = false;
            if (!running) return;
            if (refusal != null)
            {
                running = false;
                AbortStart(refusal);
                return;
            }
            if (msg.Clock is { } clock)
            {
                hostClockAtStart = clock;
                hostClockReceivedAt = receivedAt;
                eventClockSynced = false;
                pingClock = null;
            }
            ResetVisualSyncState();
            lastSelfPose = null;
            peerNatives?.TagSeats(Plugin.Game.World.Party, RemoteSeats());
            TagBotSeats();
            Plugin.UmadChain.OnMultiplayerStageStarted(msg.IsChainedFollowup, msg.AdvanceCooldownsSec);
            TryStartDebugBotReplay();
            DiagnosticLog.Info($"[UmadChain] Peer transitioned to P{msg.StageIndex + 1} ({UmadEncounterChain.Stages[Session.ChainCurrentStage].Label}).");
        });
    }

    private void ResetChainRunState()
    {
        mpChainActive = false;
        mpChainStageIndex = -1;
        mpChainPendingNext = -1;
        mpChainWaitRemaining = 0f;
        hostChainStageTransitionPending = false;
        pendingChainTransition = null;
        Session.ChainCurrentStage = -1;
    }
}
