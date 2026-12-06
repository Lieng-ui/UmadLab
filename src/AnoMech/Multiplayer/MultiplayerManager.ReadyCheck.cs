using System;
using System.Collections.Generic;
using System.Linq;
using AnoMech.Core;
using AnoMech.Core.Game.Party;

namespace AnoMech.Multiplayer;

public sealed partial class MultiplayerManager
{
    // ---- Pre-start Ready Check, Real-Time Seat Claiming & 8-Player Swap ----

    private const float ReadyCountdownSeconds = 2.0f;
    private const long SwapRequestTimeoutMs = 20_000;
    private const float ReadyCountdownBroadcastInterval = 0.25f;

    private int readyCheckSequence;
    private float? readyCountdownRemaining;
    private float readyCountdownBroadcastTimer;
    private float? peerDisplayCountdown;
    private readonly Dictionary<Guid, long> swapExpiryMs = new();

    public bool IsReadyCheckActive => Session.ReadyCheck is { Active: true };

    public float? ReadyCountdownDisplay =>
        IsHost ? readyCountdownRemaining : (peerDisplayCountdown ?? Session.ReadyCheck?.CountdownRemainingSec);

    public bool IsPeerReady(Guid peerId) =>
        Session.ReadyCheck is { Active: true } rc && rc.ReadyPeers.Contains(peerId);

    public void SetReady(bool ready)
    {
        if (relay == null || !IsReadyCheckActive) return;
        if (IsHost) ApplySetReady(MyPeerId, ready);
        else _ = Send(new SetReadyMessage(MyPeerId, ready));
    }

    public void RequestSwapRole(PartyRole targetRole)
    {
        if (relay == null) return;
        if (IsHost) ApplySwapRequest(MyPeerId, targetRole);
        else _ = Send(new SwapRoleRequestMessage(MyPeerId, targetRole));
    }

    public void RespondSwapRequest(Guid requestId, bool accept)
    {
        if (relay == null) return;
        if (IsHost) ApplySwapResponse(MyPeerId, requestId, accept);
        else _ = Send(new SwapRoleResponseMessage(MyPeerId, requestId, accept));
    }

    public void CancelReadyCheck()
    {
        if (!IsHost || !IsReadyCheckActive) return;
        DiagnosticLog.Info("[Multiplayer] Host cancelled the Ready Check.");
        Session.ReadyCheck = null;
        ResetReadyCheckLocalState();
        BroadcastLobbyState();
    }

    public void CancelReadyCountdown()
    {
        if (relay == null || !IsReadyCheckActive) return;
        if (IsHost) ApplyCancelCountdownOrReady(MyPeerId);
        else _ = Send(new CancelReadyCheckMessage(MyPeerId));
    }

    private void OpenReadyCheck()
    {
        if (!IsHost) return;
        ResetReadyCheckLocalState();
        Session.ReadyCheck = new ReadyCheckState(++readyCheckSequence, true, [], null, []);
        StartCheckFailureReason = null;
        RunEndReason = null;
        DiagnosticLog.Info($"[Multiplayer] Host opened Ready Check #{readyCheckSequence}.");
        BroadcastLobbyState();
    }

    private void ApplySetReady(Guid peerId, bool ready)
    {
        if (!IsHost || Session.ReadyCheck is not { Active: true } rc || Session.Started) return;
        if (!Session.Names.ContainsKey(peerId)) return;

        var readyPeers = rc.ReadyPeers.ToHashSet();
        if (ready)
        {
            if (Session.RoleOf(peerId) == null || IsVersionMismatched(peerId))
                return;
            readyPeers.Add(peerId);
        }
        else
        {
            readyPeers.Remove(peerId);
        }

        Session.ReadyCheck = rc with { ReadyPeers = readyPeers.ToList() };
        EvaluateReadyCountdown();
        BroadcastLobbyState();
    }

    private void ApplySwapRequest(Guid fromPeer, PartyRole targetRole)
    {
        if (!IsHost || Session.Started || !Enum.IsDefined(targetRole)) return;
        if (!Session.Names.ContainsKey(fromPeer) || IsVersionMismatched(fromPeer)) return;

        if (!Session.ClaimedBy.TryGetValue(targetRole, out var holder))
        {
            ApplyClaim(fromPeer, targetRole);
            return;
        }
        if (holder == fromPeer) return;

        var rc = Session.ReadyCheck ?? new ReadyCheckState(++readyCheckSequence, false, [], null, []);
        var swaps = (rc.PendingSwaps ?? []).ToList();
        for (var i = swaps.Count - 1; i >= 0; i--)
        {
            if (swaps[i].FromPeerId != fromPeer) continue;
            swapExpiryMs.Remove(swaps[i].RequestId);
            swaps.RemoveAt(i);
        }

        var req = new SwapRequestState(
            Guid.NewGuid(),
            fromPeer,
            holder,
            Session.RoleOf(fromPeer),
            targetRole);
        swaps.Add(req);
        swapExpiryMs[req.RequestId] = NowMs + SwapRequestTimeoutMs;

        DiagnosticLog.Info($"[Multiplayer] Swap requested: {Session.NameOf(fromPeer)} ({req.FromRole?.ToString() ?? "unseated"}) -> {Session.NameOf(holder)} ({targetRole}).");
        Session.ReadyCheck = rc with { PendingSwaps = swaps };
        if (rc.Active)
            EvaluateReadyCountdown();
        BroadcastLobbyState();
    }

    private void ApplySwapResponse(Guid responder, Guid requestId, bool accept)
    {
        if (!IsHost || Session.Started || Session.ReadyCheck is not { PendingSwaps: { Count: > 0 } } rc) return;

        var swaps = rc.PendingSwaps.ToList();
        var idx = swaps.FindIndex(s => s.RequestId == requestId);
        if (idx < 0) return;

        var req = swaps[idx];

        if (responder == req.FromPeerId && !accept)
        {
            swaps.RemoveAt(idx);
            swapExpiryMs.Remove(req.RequestId);
            DiagnosticLog.Info($"[Multiplayer] {Session.NameOf(responder)} cancelled swap request for {req.ToRole}.");
            Session.ReadyCheck = rc.Active || swaps.Count > 0 ? rc with { PendingSwaps = swaps } : null;
            BroadcastLobbyState();
            return;
        }

        if (responder != req.ToPeerId) return;

        swaps.RemoveAt(idx);
        swapExpiryMs.Remove(req.RequestId);

        if (!accept)
        {
            DiagnosticLog.Info($"[Multiplayer] {Session.NameOf(responder)} declined swap request from {Session.NameOf(req.FromPeerId)}.");
            Session.ReadyCheck = rc.Active || swaps.Count > 0 ? rc with { PendingSwaps = swaps } : null;
            BroadcastLobbyState();
            return;
        }

        if (!Session.ClaimedBy.TryGetValue(req.ToRole, out var currentHolder) || currentHolder != req.ToPeerId)
        {
            Session.ReadyCheck = rc.Active || swaps.Count > 0 ? rc with { PendingSwaps = swaps } : null;
            BroadcastLobbyState();
            return;
        }

        var fromCurrentRole = Session.RoleOf(req.FromPeerId);
        Session.ClaimedBy.Remove(req.ToRole);
        if (fromCurrentRole is { } oldFromRole)
            Session.ClaimedBy.Remove(oldFromRole);

        Session.ClaimedBy[req.ToRole] = req.FromPeerId;
        if (fromCurrentRole is { } returnRole)
            Session.ClaimedBy[returnRole] = req.ToPeerId;

        for (var i = swaps.Count - 1; i >= 0; i--)
        {
            if (swaps[i].FromPeerId == req.FromPeerId || swaps[i].ToPeerId == req.FromPeerId
                || swaps[i].FromPeerId == req.ToPeerId || swaps[i].ToPeerId == req.ToPeerId)
            {
                swapExpiryMs.Remove(swaps[i].RequestId);
                swaps.RemoveAt(i);
            }
        }

        var readyPeers = rc.ReadyPeers.Where(id => id != req.FromPeerId && id != req.ToPeerId).ToList();
        DiagnosticLog.Info($"[Multiplayer] Swap completed: {Session.NameOf(req.FromPeerId)} <-> {Session.NameOf(req.ToPeerId)} ({fromCurrentRole?.ToString() ?? "unseated"} <-> {req.ToRole}).");

        if (rc.Active)
        {
            readyCountdownRemaining = null;
            Session.ReadyCheck = rc with
            {
                ReadyPeers = readyPeers,
                CountdownRemainingSec = null,
                PendingSwaps = swaps,
            };
            EvaluateReadyCountdown();
        }
        else
        {
            Session.ReadyCheck = swaps.Count > 0 ? rc with { PendingSwaps = swaps } : null;
        }
        BroadcastLobbyState();
    }

    private void ApplyCancelCountdownOrReady(Guid peerId)
    {
        if (!IsHost || Session.ReadyCheck is not { Active: true } rc || Session.Started) return;
        readyCountdownRemaining = null;
        readyCountdownBroadcastTimer = 0f;
        var readyPeers = rc.ReadyPeers.Where(id => id != peerId).ToList();
        DiagnosticLog.Info($"[Multiplayer] {Session.NameOf(peerId)} cancelled ready countdown / un-readied.");
        Session.ReadyCheck = rc with { ReadyPeers = readyPeers, CountdownRemainingSec = null };
        EvaluateReadyCountdown();
        BroadcastLobbyState();
    }

    private void OnSeatChangedDuringReadyCheck(Guid peerId)
    {
        if (!IsHost || Session.ReadyCheck is not { } rc) return;

        var readyPeers = rc.ReadyPeers.Where(id => id != peerId).ToList();
        var swaps = (rc.PendingSwaps ?? []).ToList();
        for (var i = swaps.Count - 1; i >= 0; i--)
        {
            if (swaps[i].FromPeerId == peerId || swaps[i].ToPeerId == peerId)
            {
                swapExpiryMs.Remove(swaps[i].RequestId);
                swaps.RemoveAt(i);
            }
        }

        if (!rc.Active)
        {
            Session.ReadyCheck = swaps.Count > 0 ? rc with { PendingSwaps = swaps } : null;
            return;
        }

        Session.ReadyCheck = rc with
        {
            ReadyPeers = readyPeers,
            PendingSwaps = swaps,
        };
        EvaluateReadyCountdown();
    }

    private void OnRosterOrConfigChangedDuringReadyCheck(Guid? departedPeer = null, bool clearAllReady = false)
    {
        if (!IsHost || Session.ReadyCheck is not { } rc) return;

        var swaps = (rc.PendingSwaps ?? []).ToList();
        if (departedPeer is { } departed)
        {
            for (var i = swaps.Count - 1; i >= 0; i--)
            {
                if (swaps[i].FromPeerId == departed || swaps[i].ToPeerId == departed)
                {
                    swapExpiryMs.Remove(swaps[i].RequestId);
                    swaps.RemoveAt(i);
                }
            }
        }

        if (!rc.Active)
        {
            Session.ReadyCheck = swaps.Count > 0 ? rc with { PendingSwaps = swaps } : null;
            return;
        }

        var readyPeers = clearAllReady
            ? new List<Guid>()
            : rc.ReadyPeers.Where(id => id != departedPeer && id != MyPeerId && Session.Names.ContainsKey(id)).ToList();

        if (!clearAllReady && departedPeer == null && rc.ReadyPeers.Contains(MyPeerId))
            readyPeers.Add(MyPeerId);

        readyCountdownRemaining = null;
        Session.ReadyCheck = rc with
        {
            ReadyPeers = readyPeers,
            CountdownRemainingSec = null,
            PendingSwaps = swaps,
        };
        EvaluateReadyCountdown();
    }

    private void EvaluateReadyCountdown()
    {
        if (!IsHost || Session.ReadyCheck is not { Active: true } rc) return;

        var validRoster = Session.Names.Keys.Count > 0
            && Session.Names.Keys.All(id =>
                Session.RoleOf(id) != null
                && !IsVersionMismatched(id)
                && rc.ReadyPeers.Contains(id));

        if (validRoster)
        {
            if (readyCountdownRemaining == null)
            {
                readyCountdownRemaining = ReadyCountdownSeconds;
                readyCountdownBroadcastTimer = 0f;
                Session.ReadyCheck = rc with { CountdownRemainingSec = ReadyCountdownSeconds };
                DiagnosticLog.Info("[Multiplayer] All members seated & ready -- starting 2s auto-launch countdown.");
            }
        }
        else if (readyCountdownRemaining != null || rc.CountdownRemainingSec != null)
        {
            readyCountdownRemaining = null;
            readyCountdownBroadcastTimer = 0f;
            Session.ReadyCheck = rc with { CountdownRemainingSec = null };
        }
    }

    private void TickReadyCheck(float deltaSeconds)
    {
        if (!IsHost || Session.ReadyCheck is not { } rc) return;

        var expiredChanged = false;
        if (rc.PendingSwaps is { Count: > 0 } existingSwaps)
        {
            var nowMs = NowMs;
            var kept = new List<SwapRequestState>(existingSwaps.Count);
            foreach (var swap in existingSwaps)
            {
                if (swapExpiryMs.TryGetValue(swap.RequestId, out var expiresAt) && nowMs >= expiresAt)
                {
                    swapExpiryMs.Remove(swap.RequestId);
                    expiredChanged = true;
                    continue;
                }
                kept.Add(swap);
            }
            if (expiredChanged)
            {
                rc = rc.Active || kept.Count > 0 ? rc with { PendingSwaps = kept } : null;
                Session.ReadyCheck = rc;
                if (rc == null)
                {
                    BroadcastLobbyState();
                    return;
                }
            }
        }

        if (rc.Active && readyCountdownRemaining is { } remaining)
        {
            remaining -= deltaSeconds;
            if (remaining <= 0f)
            {
                if (CheckOwnStartReadiness(out var settling) is { } ownReason)
                {
                    Session.ReadyCheck = null;
                    ResetReadyCheckLocalState();
                    StartCheckFailureReason = settling != null
                        ? $"无法开始：等待 {Session.NameOf(MyPeerId)} 状态稳定..."
                        : $"无法开始：{Session.NameOf(MyPeerId)} {ownReason}";
                    DiagnosticLog.Warn($"[Multiplayer] Auto-launch aborted at countdown 0: {StartCheckFailureReason}");
                    BroadcastLobbyState();
                    return;
                }

                Session.ReadyCheck = null;
                ResetReadyCheckLocalState();
                DiagnosticLog.Info("[Multiplayer] 2s Ready countdown finished -- launching scenario.");
                ActuallyStartScenario();
                return;
            }

            readyCountdownRemaining = remaining;
            readyCountdownBroadcastTimer += deltaSeconds;
            if (readyCountdownBroadcastTimer >= ReadyCountdownBroadcastInterval)
            {
                readyCountdownBroadcastTimer = 0f;
                Session.ReadyCheck = rc with { CountdownRemainingSec = remaining };
                BroadcastLobbyState();
                return;
            }
        }

        if (expiredChanged)
            BroadcastLobbyState();
    }

    private void TickReadyCheckPeer(float deltaSeconds)
    {
        if (IsHost || Session.ReadyCheck is not { Active: true } rc)
        {
            peerDisplayCountdown = null;
            return;
        }
        if (rc.CountdownRemainingSec == null)
        {
            peerDisplayCountdown = null;
            return;
        }
        if (peerDisplayCountdown is { } cur)
            peerDisplayCountdown = MathF.Max(0f, cur - deltaSeconds);
        else
            peerDisplayCountdown = rc.CountdownRemainingSec;
    }

    private void SyncPeerReadyCheckFromLobby()
    {
        if (IsHost) return;
        peerDisplayCountdown = Session.ReadyCheck is { Active: true, CountdownRemainingSec: { } sec }
            ? sec
            : null;
    }

    private void ResetReadyCheckLocalState()
    {
        readyCountdownRemaining = null;
        readyCountdownBroadcastTimer = 0f;
        peerDisplayCountdown = null;
        swapExpiryMs.Clear();
    }

    private void EnforceReadyCheckConnection()
    {
        if (!IsReadyCheckActive) return;
        if (IsConnected && !IsRadminRequiredAndOffline) return;

        DiagnosticLog.Warn("[Multiplayer] Closing Ready Check because relay or Radmin VPN disconnected.");
        if (IsHost)
        {
            Session.ReadyCheck = null;
            ResetReadyCheckLocalState();
            if (IsConnected) BroadcastLobbyState();
            else LobbyChanged?.Invoke();
        }
        else
        {
            Session.ReadyCheck = null;
            ResetReadyCheckLocalState();
            LobbyChanged?.Invoke();
        }
    }
}
