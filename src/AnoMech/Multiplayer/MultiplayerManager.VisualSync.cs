using System;
using System.Collections.Generic;
using System.Linq;
using AnoMech.Core.Game.Party;
using AnoMech.Core.Native.Implementations;
using AnoMech.Core.Native.Interfaces;
using AnoMech.Core.SimObjects;
using FFXIVClientStructs.FFXIV.Client.Game.Object;

namespace AnoMech.Multiplayer;

public sealed partial class MultiplayerManager
{
    private const float AppearancePollIntervalSeconds = 0.5f;
    private const long VisualSyncMinIntervalMs = 100;
    private const uint UnsentTargetSentinel = uint.MaxValue;

    private string? ownAppearanceData;
    private float appearancePollTimer;

    private uint lastSentTargetActor = UnsentTargetSentinel;
    private bool? lastSentWeaponDrawn;
    private long lastVisualSyncMs;
    private readonly Dictionary<PartyRole, uint> hostRoleTargets = new();
    private readonly Dictionary<PartyRole, bool> hostRoleWeapons = new();

    private void CaptureInitialOwnAppearance()
    {
        ownAppearanceData = Natives.BattleCharas.LocalPlayer.CaptureAppearance()?.Data;
        appearancePollTimer = 0f;
    }

    private void TickOwnAppearance(float deltaSeconds)
    {
        if (running) return;
        appearancePollTimer += deltaSeconds;
        if (appearancePollTimer < AppearancePollIntervalSeconds) return;
        appearancePollTimer = 0f;

        var current = Natives.BattleCharas.LocalPlayer.CaptureAppearance()?.Data;
        if (current == null || current == ownAppearanceData) return;

        ownAppearanceData = current;
        if (IsHost)
        {
            Session.Appearances[MyPeerId] = current;
            BroadcastLobbyState();
        }
        else
        {
            Transmit(NewHello(LocalClassJob));
        }
    }

    private void ResetVisualSyncState()
    {
        lastSentTargetActor = UnsentTargetSentinel;
        lastSentWeaponDrawn = null;
        lastVisualSyncMs = 0;
        hostRoleTargets.Clear();
        hostRoleWeapons.Clear();
    }

    private void TickVisualSync()
    {
        if (!running || MyClaimedRole is not { } myRole) return;
        if (IsHost && !hostScenarioStarted) return;
        if (!IsHost && (!peerRunStarted || replay == null)) return;

        var firstSync = lastSentWeaponDrawn == null;
        if (!firstSync && NowMs - lastVisualSyncMs < VisualSyncMinIntervalMs) return;

        var weaponDrawn = Natives.BattleCharas.LocalPlayer.IsWeaponDrawn;
        var rawTargetId = Plugin.TargetManager?.Target?.GameObjectId ?? 0UL;

        if (IsHost)
        {
            var (targetActor, targetObj) = ResolveHostOwnTarget(rawTargetId);
            if (targetActor != lastSentTargetActor)
            {
                lastSentTargetActor = targetActor;
                lastVisualSyncMs = NowMs;
                ShowTarget(myRole, targetObj);
            }
            if (lastSentWeaponDrawn != weaponDrawn)
            {
                lastSentWeaponDrawn = weaponDrawn;
                lastVisualSyncMs = NowMs;
                ShowWeaponDrawn(myRole, weaponDrawn);
            }
        }
        else if (replay is { } r)
        {
            var targetActor = r.HostActorOfObject(rawTargetId);
            if (targetActor != lastSentTargetActor || lastSentWeaponDrawn != weaponDrawn)
            {
                lastSentTargetActor = targetActor;
                lastSentWeaponDrawn = weaponDrawn;
                lastVisualSyncMs = NowMs;
                _ = Send(new PeerTargetMessage(MyPeerId, targetActor, weaponDrawn));
            }
        }
    }

    private static (uint Actor, GameObjectId ObjectId) ResolveHostOwnTarget(ulong rawTargetId)
    {
        var entityId = (uint)rawTargetId;
        var noTarget = new GameObjectId { ObjectId = NoTargetId, Type = 0 };
        if (entityId is 0 or NoTargetId) return (PacketActor.None, noTarget);

        var world = Plugin.Game.World;
        foreach (var (role, member) in world.Party.FilledSlots())
            if (member.EntityId == entityId)
                return (PacketActor.Seat(role), member.GameObjectId);

        foreach (var enemy in world.Children.OfType<SimEnemy>())
            if (enemy.IsActive && enemy.EntityId == entityId)
                return (enemy.EntityId, enemy.GameObjectId);

        return (PacketActor.None, noTarget);
    }

    private void OnPeerTargetReceived(PeerTargetMessage msg)
    {
        if (!IsHost || !running || !hostScenarioStarted) return;
        if (Session.RoleOf(msg.PeerId) is not { } seat) return;

        var validTarget = msg.Target == PacketActor.None
            || PacketActor.IsSeat(msg.Target, out _)
            || PacketActor.IsSpawned(msg.Target);
        var requestedActor = validTarget ? msg.Target : PacketActor.None;

        var resolvedObj = requestedActor == PacketActor.None ? null : HostObjectOf(requestedActor);
        var resolvedActor = resolvedObj != null ? requestedActor : PacketActor.None;
        var objId = resolvedObj ?? new GameObjectId { ObjectId = NoTargetId, Type = 0 };

        if (!hostRoleTargets.TryGetValue(seat, out var prevTarget) || prevTarget != resolvedActor)
        {
            hostRoleTargets[seat] = resolvedActor;
            ShowTarget(seat, objId);
        }
        if (!hostRoleWeapons.TryGetValue(seat, out var prevDrawn) || prevDrawn != msg.WeaponDrawn)
        {
            hostRoleWeapons[seat] = msg.WeaponDrawn;
            ShowWeaponDrawn(seat, msg.WeaponDrawn);
        }
    }

    private void ShowTarget(PartyRole seat, GameObjectId target)
    {
        if (recorder is not { } r || Plugin.Game.World.Party.Get(seat) is not { } member) return;
        r.ShownBy(seat, () => member.ActorControl.SetTarget(target));
    }

    private void ShowWeaponDrawn(PartyRole seat, bool drawn)
    {
        if (recorder is not { } r || Plugin.Game.World.Party.Get(seat) is not { } member) return;
        r.ShownBy(seat, () => member.ActorControl.SetWeaponDrawn(drawn));
    }

    public void ClearLocalPuppetTargets()
    {
        var party = Plugin.Game?.World?.Party;
        if (party == null) return;
        var noTarget = new GameObjectId { ObjectId = NoTargetId, Type = 0 };
        foreach (var member in party.AllMembers())
        {
            if (member is not SimNetworkPuppet puppet) continue;
            var slot = puppet.Proxy?.Slot ?? -1;
            if (slot >= 0)
                BattleCharaProxy.ForSlot(slot).ActorControlTarget(0x32, noTarget);
        }
    }
}
