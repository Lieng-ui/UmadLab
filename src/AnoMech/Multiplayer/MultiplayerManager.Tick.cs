using System;
using System.Collections.Generic;
using System.Linq;
using AnoMech.Core;
using AnoMech.Core.Native.Interfaces;
using AnoMech.Core.SimObjects;

namespace AnoMech.Multiplayer;

public sealed partial class MultiplayerManager
{
    // ---- Per-frame tick (framework thread; see Plugin.OnFrameworkUpdate) ----

    // Local end-of-run bookkeeping only; doesn't touch the relay, session or roster.
    private void EndHostRunLocally()
    {
        running = false;
        hostRunParams = null;
        pendingEntered = null;
        hostStageSetFor = null;
        DebugBotControl.Enabled = false;
        Plugin.Game.PartyMemberKilled -= OnPartyMemberKilledHost;
        Session.Started = false; // or the Start button stays disabled
        ResetChainRunState();
        ResetVisualSyncState();
    }

    // Tick()'s edge trigger fires once per run (hostScenarioStarted), so a Reset followed by
    // a separate Leave relies on OnInstanceExited for the Leave half.
    //
    // returnedToInn is caller-supplied: Leave()/Reset() do their work in a deferred
    // Framework.Run callback, so IsInInstance read right after Leave() still says true.
    private void BroadcastRunEnded(bool returnedToInn, string? reason = null)
    {
        FlushPackets(force: true);
        EndHostRunLocally();
        _ = Send(LobbyMessage());
        DiagnosticLog.Info($"[Multiplayer] Run ended (ReturnedToInn={returnedToInn}) -- broadcasting EndMessage.");
        _ = Send(new EndMessage(ReturnedToInn: returnedToInn, Reason: reason));
        if (reason != null) AnnounceRunEnded(reason);
        endSentReturnedToInn = returnedToInn;
        LobbyChanged?.Invoke();
    }

    // The stay's last end went out with ReturnedToInn, so the zone going away says nothing new.
    private bool endSentReturnedToInn;

    // The stay is over, however it ended: the natives go back to the real ones. On the host this
    // follows the teardown, which peers still need; a peer's own leave path lifts its natives
    // before the teardown (LeavePeerStay), and this catches the zone going away under it.
    private void OnInstanceExited()
    {
        if (IsHost)
        {
            FlushPackets(force: true);
            recorder?.Uninstall();
            recorder = null;
            if (endSentReturnedToInn) return;
            BroadcastRunEnded(returnedToInn: true);
            return;
        }
        replay?.Clear();
        replay = null;
        peerNatives?.Uninstall();
        peerNatives = null;
        peerEnteredInstance = false;
        peerRunStarted = false;
        ResetChainRunState();
    }

    // Subscribed on first Tick (Plugin.Game isn't set at field-init time); the
    // handlers gate on IsHost.
    private bool gameEventsSubscribed;

    private void SubscribeGameEventsOnce()
    {
        if (gameEventsSubscribed) return;
        gameEventsSubscribed = true;
        Plugin.Game.InstanceExited += OnInstanceExited;
        Plugin.Game.RunFinished += OnHostGameRunFinished;
        Natives.UserActions.Acted += OnActed;
        Plugin.Game.World.Announced += text =>
        {
            if (!IsHost || stream == null) return;
            _ = Send(new AnnouncementMessage(text));
        };
        Plugin.Game.World.RoleChatEmitted += (targetRole, text) =>
        {
            if (!IsHost || stream == null) return;
            if (targetRole is { } role
                && (!Session.ClaimedBy.TryGetValue(role, out var peerId) || peerId == MyPeerId))
                return;
            _ = Send(new AnnouncementMessage(text, targetRole, RawChat: true));
        };
    }

    // A peer heard from after its held leave came back (pongs arrive every ping); one that
    // stays silent for the stale timeout really left.
    private void ConfirmDeferredLeaves()
    {
        var now = NowMs;
        foreach (var (peerId, heldAt) in deferredLeaveMs.ToList())
        {
            if (peerLastSeenMs.GetValueOrDefault(peerId, long.MinValue) > heldAt)
            {
                deferredLeaveMs.Remove(peerId);
                continue;
            }
            if (now - heldAt < PeerStaleTimeoutMs) continue;
            DiagnosticLog.Info($"[Multiplayer] {Session.NameOf(peerId)} stayed silent after their held leave -- removing them.");
            RemovePeer(peerId);
        }
    }

    // The run's packets, at most PacketSendsPerSecond messages of them; force sends what's
    // pending before something the peers must read after it.
    private const float PacketSendInterval = 1f / 60f;
    private float sincePacketSend = PacketSendInterval;

    private void FlushPackets(bool force = false)
    {
        if (recorder is not { HasPending: true } r) return;
        if (!force && sincePacketSend < PacketSendInterval) return;
        sincePacketSend = 0f;
        _ = Send(new GamePacketsMessage(r.Drain()));
    }

    // As Game.EnterAndStart waits after seating: the doppels stand on every client before the
    // run talks to them.
    private const float StageSettleSeconds = 2f;

    private void TickHostEntry(float deltaSeconds)
    {
        if (!running || hostRunParams is not { } p || pendingEntered is not { } pending) return;
        if (pending.Count > 0) return;
        if (hostStageSetFor is not { } settled) return;
        hostStageSetFor = settled + deltaSeconds;
        if (hostStageSetFor < StageSettleSeconds) return;
        pendingEntered = null;
        hostStageSetFor = null;
        // What the stage sent goes ahead of the Start; everything after it is the run's.
        FlushPackets(force: true);
        recorder!.Recording = true;
        DiagnosticLog.Info("[Multiplayer] Host: everyone is in -- starting the run.");
        Plugin.Game.StartScenario(p, OnHostStartResolved);
    }

    public void Tick(float deltaSeconds)
    {
        if (deltaSeconds is > 0f and < MaxFrameSampleSeconds)
            averageFrameSeconds += (deltaSeconds - averageFrameSeconds) * FrameSmoothing;
        sincePacketSend += deltaSeconds;
        StampEventClock();
        SubscribeGameEventsOnce();
        DrainPendingMessages();
        TickReconnect();
        EnforceReadyCheckConnection();
        CheckEasyTierJoinHandshakeTimeout();

        if (relay is { IsConnected: true } && !TickLink(deltaSeconds)) return;
        TickRun(deltaSeconds);
    }

    private void CheckEasyTierJoinHandshakeTimeout()
    {
        if (IsHost || everHeardFromHost || ActiveTransport != MultiplayerTransport.EasyTier)
            return;
        if (easyTierJoinStartedMs <= 0 || (NowMs - easyTierJoinStartedMs) <= EasyTierJoinNoHostTimeoutMs)
            return;

        DiagnosticLog.Warn("[EasyTier] Peer joined virtual network but received no response from host within timeout.");
        LeaveSessionInternal(notifyOthers: false);
        SessionEndReason = "未收到房主响应（房主可能已解散或房间码已过期）。";
        LobbyChanged?.Invoke();
    }

    // What needs the link up: the Hello until it's answered, the ping cycle and the liveness it
    // checks, the lobby's start check. False once the session is over.
    private bool TickLink(float deltaSeconds)
    {
        AnnounceOwnJobIfChanged();
        TickOwnAppearance(deltaSeconds);
        ResendHelloUntilAcknowledged(deltaSeconds);

        if (IsHost)
        {
            pingTimer += deltaSeconds;
            if (pingTimer >= PingIntervalSeconds)
            {
                pingTimer = 0f;
                SendPingAndRefreshStatuses();
            }

            if (deferredLeaveMs.Count > 0) ConfirmDeferredLeaves();
            if (running && Plugin.Game.World.Map.IsInInstance) EndRunIfBehind();
        }

        if (IsHost)
        {
            if (startWait.Tick()) LobbyChanged?.Invoke();
            TickReadyCheck(deltaSeconds);
        }
        else
        {
            AnswerStartCheck(deltaSeconds);
            TickReadyCheckPeer(deltaSeconds);
        }
        return true;
    }

    // The run goes on whether the link is up or not: what it sends meanwhile goes out once the
    // link is back (SessionStream).
    private void TickRun(float deltaSeconds)
    {
        if (!running) return;
        TrackOwnVelocity(deltaSeconds);

        if (IsHost)
        {
            TickHostEntry(deltaSeconds);
            if (Plugin.Game.ActiveScenario != null)
            {
                if (!hostScenarioStarted)
                {
                    hostScenarioStarted = true;
                    AnnounceStart();
                }
            }
            else if (!hostScenarioStarted)
            {
                return;
            }
            else
            {
                // Reset/Leave's deferred work is done by now, so IsInInstance is safe to read
                // here (see BroadcastRunEnded).
                BroadcastRunEnded(!Plugin.Game.World.Map.IsInInstance);
                return;
            }
            recorder?.RecordAfflictions(Plugin.Game.World.Party);
            if (!hostChainStageTransitionPending) FlushPackets();
            TickHostChainTransition(deltaSeconds);
            if (!aiReplayStateSent) TrySendAiReplayState();
            SendMidRunUpdate();
            SendForcedMoves();
            TickVisualSync();
            BroadcastRoles();
        }
        else
        {
            if (!peerEnteredInstance) return; // this run's zone entry is still queued
            if (!Plugin.Game.World.Map.IsInInstance)
            {
                DiagnosticLog.Info("[Multiplayer] Peer's zone was unloaded out from under the run (IsInInstance went false) -- stopping locally.");
                running = false;
                StopDebugBotReplay();
                return;
            }
            replay?.Tick();
            TickDebugBotReplay(deltaSeconds);
            SyncClockToHost();
            CatchUpClockToHost();
            TickVisualSync();
            SendSelfPose();
        }
    }
}
