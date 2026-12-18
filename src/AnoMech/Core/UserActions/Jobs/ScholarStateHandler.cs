using System;
using System.Linq;
using System.Numerics;
using AnoMech.Core.Game;
using AnoMech.Core.Native.Implementations;
using AnoMech.Core.Native.Interfaces;
using AnoMech.Core.SimObjects;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace AnoMech.Core.UserActions.Jobs;

// Scholar state, mutual-exclusion lockouts, Seraph Job Gauge timer & native Sacred Soil dome:
//  - Spawns a visible 3D fairy NPC (Eos: BNpcBase 1008 / Name 1398; Seraph: 10487 / 8227) and
//    calls SetOwner(player.EntityId) once spawned so the client treats it as the player's own pet.
//  - Updates ScholarGauge.SeraphTimer (22000ms -> 0) so the native blue Seraph wing & countdown
//    appear on the Scholar Job Gauge during Summon Seraph.
//  - Enforces real FFXIV 7.x mutual exclusions via AdjustActionStatus + UseActionDetour guard.
//  - Renders Sacred Soil (188) using native StaticVfx (vfx/action/ab_swl_abl053/eff/ab_swl053t0g.avfx)
//    at the exact placed location, removing it cleanly at 15s / reset; updates status 299 every 0.2s
//    so entering the dome grants the buff and stepping out removes it immediately.
//  - Renders native Fey Union (Aetherpact 7437) tether via fairyNpc.ActorControl.SetTether / ClearTether.
internal sealed unsafe class ScholarStateHandler : IUserActionHandler
{
    private const uint SummonEos = 17215;
    private const uint SacredSoil = 188;
    private const uint WhisperingDawn = 16537;
    private const uint FeyIllumination = 16538;
    private const uint FeyBlessing = 16543;
    private const uint Aetherpact = 7437;
    private const uint DissolveUnion = 7869;
    private const uint DeploymentTactics = 3585;
    private const uint Dissipation = 3587;
    private const uint SummonSeraph = 16545;
    private const uint Consolation = 16546;
    private const uint Seraphism = 37014;

    // Pet-executed action IDs verified from CN ACT network logs
    private const uint PetEmbrace = 802;                // 0x0322 仙光的拥抱
    private const uint PetWhisperingDawn = 803;         // 0x0323 仙光的低语
    private const uint PetFeyIllumination = 805;        // 0x0325 异想的幻光
    private const uint PetFeyUnion = 7438;              // 0x1D0E 异想的融光
    private const uint PetFeyBlessing = 16544;          // 0x40A0 异想的祥光
    private const uint PetConsolation = 16547;          // 0x40A3 炽天使 慰藉
    private const uint PetSeraphicVeil = 16548;         // 0x40A4 炽天使 炽天的幕帘
    private const uint PetAngelsWhisper = 16550;        // 0x40A6 炽天使 天使的低语
    private const uint PetSeraphicIllumination = 16551; // 0x40A7 炽天使 炽天的幻光

    private const uint Adloquium = 185;
    private const uint Succor = 186;
    private const uint Concitation = 37013;
    private const uint Manifestation = 37015;
    private const uint Accession = 37016;

    // Verified from CN ACT network logs: Eos (0x3F0 / 0x576) & Seraph (0x28F7 / 0x2023)
    private const uint EosBNpcBaseId = 1008;
    private const uint EosNameId = 1398;
    private const uint SeraphBNpcBaseId = 10487;
    private const uint SeraphNameId = 8227;

    // Verified from abl053.tmb in user's CN client
    private const string SacredSoilAvfxPath = "vfx/common/eff/abi_swl053g.avfx";

    private const ushort GalvanizeStatus = 297;
    private const ushort SacredSoilMitStatus = 299;
    private const ushort DissipationStatus = 791;
    private const ushort EmergencyTacticsStatus = 792;
    private const ushort FeyUnionStatus = 1223;
    private const ushort RecitationStatus = 1896;
    private const ushort SeraphicVeilStatus = 1917;
    private const ushort CatalyzeStatus = 1918;
    private const ushort SacredSoilZoneStatus = 1944;
    private const ushort SeraphismStatus = 3884;

    private const ushort FeyUnionTetherId = 60;
    private const uint LockedStatusCode = 573u;

    private const float SeraphDurationSec = 22f;
    private const float SacredSoilDurationSec = 15f;
    private const float SacredSoilRadius = 15f;
    private const float SacredSoilZonePollSec = 0.2f;
    private const float FairyTickIntervalSec = 3.0f;
    private const float FairyRange = 30f;
    private const float DeployRange = 30f;
    private const float EmbraceHealFraction = 0.05f;
    private const float FeyUnionHealFraction = 0.09f;
    private const float SacredSoilHotFraction = 0.025f;
    private const float BaseCritChance = 0.25f;

    private SimEnemy? fairyNpc;
    private bool fairyOwnerBound;
    private bool fairyIsSeraph;
    private bool fairyActive = true;
    private bool wasInDissipation;
    private float seraphRemaining;
    private int consolationCharges;
    private float fairyTickAccum;
    private ulong feyUnionTargetId;

    private nint sacredSoilVfx;
    private int sacredSoilGen;
    private Vector3? sacredSoilCenter;
    private float sacredSoilRemaining;
    private float sacredSoilZoneAccum;
    private float sacredSoilHotAccum;

    public void OnScenarioStart()
    {
        EndFeyUnion();
        DespawnFairyNpc();
        EndSacredSoil();
        fairyActive = true;
        fairyOwnerBound = false;
        fairyIsSeraph = false;
        wasInDissipation = false;
        seraphRemaining = 0f;
        consolationCharges = 0;
        fairyTickAccum = 0f;
        feyUnionTargetId = 0;
        if (PlayerJob.Current == JobId.Scholar)
        {
            WriteSeraphTimer(0f);
            if (Plugin.Game?.Player is { } player)
                SpawnFairyNpc(player, asSeraph: false);
        }
    }

    public uint? AdjustActionId(uint actionId)
    {
        if (PlayerJob.Current != JobId.Scholar) return null;
        if (actionId == SummonSeraph && seraphRemaining > 0f) return Consolation;
        if (actionId == Aetherpact && feyUnionTargetId != 0) return DissolveUnion;
        return null;
    }

    public uint? AdjustActionStatus(ActionType actionType, uint actionId, bool checkRecast)
    {
        if (actionType != ActionType.Action || PlayerJob.Current != JobId.Scholar) return null;
        var am = ActionManager.Instance();
        if (am == null) return null;

        if (AdjustActionId(actionId) is { } swapped && swapped != actionId)
            return AdjustActionStatus(actionType, swapped, checkRecast);

        var player = Plugin.Game?.Player;
        var inDissipation = player?.HasStatus(DissipationStatus) ?? false;
        var inSeraphism = player?.HasStatus(SeraphismStatus) ?? false;
        var inSeraph = seraphRemaining > 0f;
        var canUseFairy = fairyActive && !inDissipation;

        bool? allowed = actionId switch
        {
            // Cannot resummon Eos while Dissipated or while Seraph is active
            SummonEos => !inDissipation && !inSeraph,
            // Fairy orders (base + Seraph-swapped IDs) require an active fairy (not Dissipated)
            WhisperingDawn or PetAngelsWhisper or FeyIllumination or PetSeraphicIllumination => canUseFairy,
            // Fey Blessing is locked during Summon Seraph (not Seraphism)
            FeyBlessing => canUseFairy && !inSeraph,
            // Dissipation is mutually exclusive with Seraph and Seraphism
            Dissipation => canUseFairy && !inSeraph && !inSeraphism,
            // Summon Seraph is mutually exclusive with Dissipation and Seraphism
            SummonSeraph => canUseFairy && !inSeraph && !inSeraphism,
            // Seraphism is mutually exclusive with Dissipation and Summon Seraph
            Seraphism => canUseFairy && !inSeraph && !inSeraphism,
            // Consolation only during Seraph with remaining charges
            Consolation => canUseFairy && inSeraph && consolationCharges > 0,
            // Aetherpact cannot be used during Dissipation or Seraph, requires >= 10 Fairy Gauge
            Aetherpact => canUseFairy && !inSeraph && feyUnionTargetId == 0 && ReadFairyGauge() >= 10,
            // Dissolve Union only while Fey Union is active
            DissolveUnion => feyUnionTargetId != 0,
            _ => null,
        };

        if (allowed is null) return null;
        if (!allowed.Value) return LockedStatusCode;
        return checkRecast && am->IsRecastTimerActive(ActionType.Action, actionId) ? null : 0u;
    }

    public void OnAction(ActionType actionType, uint actionId, ulong targetId)
    {
        if (actionType != ActionType.Action || PlayerJob.Current != JobId.Scholar) return;
        var player = Plugin.Game?.Player;
        if (player == null) return;

        switch (actionId)
        {
            case SummonEos:
                fairyActive = true;
                seraphRemaining = 0f;
                consolationCharges = 0;
                fairyTickAccum = 0f;
                WriteSeraphTimer(0f);
                EndFeyUnion();
                SpawnFairyNpc(player, asSeraph: false);
                break;

            case Dissipation:
                EndFeyUnion();
                seraphRemaining = 0f;
                consolationCharges = 0;
                fairyTickAccum = 0f;
                WriteSeraphTimer(0f);
                wasInDissipation = true;
                DespawnFairyNpc();
                break;

            case SummonSeraph:
                EndFeyUnion();
                fairyActive = true;
                seraphRemaining = SeraphDurationSec;
                consolationCharges = 2;
                fairyTickAccum = 0f;
                WriteSeraphTimer(seraphRemaining);
                SpawnFairyNpc(player, asSeraph: true);
                break;

            case Consolation:
                if (consolationCharges > 0) consolationCharges--;
                ApplyFairyPartyStatusSilent(player, SeraphicVeilStatus, 30f, healFraction: 0.08f, label: "Consolation");
                PlayFairyPartyAction(player, PetConsolation, SeraphicVeilStatus);
                break;

            case WhisperingDawn:
            case PetAngelsWhisper:
                EndFeyUnion();
                ApplyFairyPartyStatusSilent(player, 315, 21f, healFraction: 0f, label: "Whispering Dawn");
                PlayFairyPartyAction(player, seraphRemaining > 0f ? PetAngelsWhisper : PetWhisperingDawn, 315);
                break;

            case FeyIllumination:
            case PetSeraphicIllumination:
                EndFeyUnion();
                ApplyFairyPartyStatusSilent(player, 317, 20f, healFraction: 0f, label: "Fey Illumination");
                PlayFairyPartyAction(player, seraphRemaining > 0f ? PetSeraphicIllumination : PetFeyIllumination, 317);
                break;

            case FeyBlessing:
                EndFeyUnion();
                ApplyFairyPartyStatusSilent(player, 0, 0f, healFraction: 0.09f, label: "Fey Blessing");
                PlayFairyPartyAction(player, PetFeyBlessing, 0);
                break;

            case Aetherpact:
                StartFeyUnion(player, targetId);
                break;

            case DissolveUnion:
                EndFeyUnion();
                break;

            case SacredSoil:
                StartSacredSoil(player);
                break;

            case DeploymentTactics:
                ResolveDeploymentTactics(player, targetId);
                break;

            case Adloquium:
            case Manifestation:
                if (!player.HasStatus(EmergencyTacticsStatus))
                    ApplyAdloquiumShield(player, targetId);
                break;

            case Succor:
            case Concitation:
            case Accession:
                if (!player.HasStatus(EmergencyTacticsStatus))
                    ApplyAoeGalvanize(player, actionId, targetId);
                break;
        }
    }

    public void OnTick(float deltaSeconds)
    {
        if (PlayerJob.Current != JobId.Scholar)
        {
            if (fairyNpc != null)
            {
                EndFeyUnion();
                DespawnFairyNpc();
            }
            if (sacredSoilVfx != nint.Zero || sacredSoilRemaining > 0f)
                EndSacredSoil();
            return;
        }

        var player = Plugin.Game?.Player;
        if (player == null || !player.IsAlive())
        {
            if (feyUnionTargetId != 0) EndFeyUnion();
            return;
        }

        TickSacredSoil(deltaSeconds);

        var inDissipation = player.HasStatus(DissipationStatus);
        if (wasInDissipation && !inDissipation)
        {
            wasInDissipation = false;
            if (fairyActive) SpawnFairyNpc(player, asSeraph: false);
        }

        if (seraphRemaining > 0f)
        {
            seraphRemaining -= deltaSeconds;
            if (seraphRemaining <= 0f)
            {
                seraphRemaining = 0f;
                consolationCharges = 0;
                WriteSeraphTimer(0f);
                if (fairyActive && !inDissipation)
                    SpawnFairyNpc(player, asSeraph: false);
            }
            else
            {
                WriteSeraphTimer(seraphRemaining);
            }
        }

        if (!fairyActive || inDissipation)
        {
            fairyTickAccum = 0f;
            return;
        }

        if (fairyNpc == null || !fairyNpc.IsActive)
        {
            SpawnFairyNpc(player, asSeraph: seraphRemaining > 0f);
        }
        else
        {
            if (!fairyOwnerBound && !fairyNpc.PacketSpawnPending && player.EntityId != 0)
            {
                fairyNpc.ActorControl.SetOwner(player.EntityId);
                fairyOwnerBound = true;
            }
            FollowScholar(player);
        }

        fairyTickAccum += deltaSeconds;
        if (fairyTickAccum < FairyTickIntervalSec) return;
        fairyTickAccum -= FairyTickIntervalSec;

        if (feyUnionTargetId != 0)
            TickFeyUnion(player);
        else
            TickAutoHeal(player);
    }

    private void SpawnFairyNpc(SimPlayer player, bool asSeraph)
    {
        DespawnFairyNpc();
        if (Plugin.Game?.World is not { } world) return;
        var spawnPos = player.Position + new Vector3(1.5f, 0f, -1.5f);
        var config = new EnemySpawnConfig(
            BNpcBaseId: asSeraph ? SeraphBNpcBaseId : EosBNpcBaseId,
            NameId: asSeraph ? SeraphNameId : EosNameId,
            Level: 100,
            Targetable: false,
            EnemyList: EnemyListMode.Never,
            Visibility: SpawnVisibility.Visible,
            Placement: new Placement(spawnPos, player.Rotation),
            Engaged: false,
            IsHostile: false);
        fairyNpc = world.SpawnEnemy(config);
        fairyOwnerBound = false;
        fairyIsSeraph = asSeraph;
    }

    private void DespawnFairyNpc()
    {
        if (fairyNpc != null)
        {
            fairyNpc.ActorControl.ClearTether();
            fairyNpc.Despawn();
            fairyNpc = null;
        }
        fairyOwnerBound = false;
        fairyIsSeraph = false;
    }

    private void ApplyFairyPartyStatusSilent(SimPlayer player, ushort statusId, float duration, float healFraction, string label)
    {
        if (Plugin.Game is not { } game) return;
        var origin = fairyNpc is { IsActive: true } ? fairyNpc : (SimCharacter)player;
        var sourceObj = origin.GameObjectId;
        foreach (var member in game.World.Party.ActiveMembers())
        {
            if (!member.IsAlive() || !InRange(origin, member, FairyRange)) continue;
            if (statusId != 0)
            {
                member.RemoveStatus(statusId);
                member.AddStatus(statusId, duration, stacks: 1, overrideStacks: true, sourceObject: sourceObj, broadcastAddEvent: false);
            }
            if (healFraction > 0f) HealMember(member, healFraction, label);
        }
    }

    private void PlayFairyPartyAction(SimPlayer player, uint petActionId, ushort statusId)
    {
        if (Plugin.Game is not { } game) return;
        if (fairyNpc is not { IsActive: true, PacketSpawnPending: false }) return;

        var origin = fairyNpc;
        var targets = game.World.Party.ActiveMembers()
            .Where(m => m.IsAlive() && InRange(origin, m, FairyRange))
            .Select(m => statusId != 0
                ? new ActionEffectTarget(m.GameObjectId, [ActionEffectEntry.StatusGain(statusId), ActionEffectEntry.ActionMarker(petActionId)])
                : new ActionEffectTarget(m.GameObjectId, [new ActionEffectEntry(0x04, 0, 0, 0, 0, 0, 5000), ActionEffectEntry.ActionMarker(petActionId)]))
            .ToList();
        if (targets.Count == 0)
            targets.Add(new ActionEffectTarget(player.GameObjectId, [ActionEffectEntry.ActionMarker(petActionId)]));

        fairyNpc.Casting.NativeActionEffect(
            petActionId, 0.6f, (ushort)petActionId, animationVariation: 1, ActionType.Action, flags: 0,
            rotation: fairyNpc.Rotation, position: fairyNpc.Position,
            animationTargetId: fairyNpc.GameObjectId, targets: targets);
    }

    private void PlayFairySingleTargetAction(SimCharacter target, uint petActionId, ushort statusId)
    {
        if (fairyNpc is not { IsActive: true, PacketSpawnPending: false }) return;
        ActionEffectEntry[] entries = statusId != 0
            ? [new ActionEffectEntry(0x04, 0, 0, 0, 0, 0, 5000), ActionEffectEntry.StatusGain(statusId), ActionEffectEntry.ActionMarker(petActionId)]
            : [new ActionEffectEntry(0x04, 0, 0, 0, 0, 0, 5000), ActionEffectEntry.ActionMarker(petActionId)];

        fairyNpc.Casting.NativeActionEffect(
            petActionId, 0.6f, (ushort)petActionId, animationVariation: 1, ActionType.Action, flags: 0,
            rotation: fairyNpc.Rotation, position: target.Position,
            animationTargetId: target.GameObjectId, targets: [new ActionEffectTarget(target.GameObjectId, entries)]);
    }

    private void FollowScholar(SimPlayer player)
    {
        if (fairyNpc == null || !fairyNpc.IsActive || fairyNpc.PacketSpawnPending) return;
        var dx = player.Position.X - fairyNpc.Position.X;
        var dz = player.Position.Z - fairyNpc.Position.Z;
        if (dx * dx + dz * dz > 6.25f)
        {
            var offset = new Vector3(player.Position.X + 1.2f, player.Position.Y, player.Position.Z - 1.2f);
            fairyNpc.MoveTo(offset);
        }
    }

    private void StartSacredSoil(SimPlayer player)
    {
        EndSacredSoil();
        Vector3 worldPos;
        if (Plugin.Game?.World is { } world)
        {
            if (Natives.PlayerInput.LastActionLocation is { } placed)
            {
                worldPos = placed;
                sacredSoilCenter = world.Coordinates.ToLocal(placed);
            }
            else
            {
                sacredSoilCenter = player.Position;
                worldPos = world.Coordinates.ToGlobal(player.Position);
            }
        }
        else
        {
            sacredSoilCenter = player.Position;
            worldPos = player.Position;
        }

        var spawnGen = ++sacredSoilGen;
        var spawnPos = worldPos;
        var spawnRot = player.Rotation;
        Plugin.Framework.RunOnTick(() =>
        {
            if (sacredSoilGen != spawnGen) return;
            sacredSoilVfx = NativeStaticVfx.Spawn(SacredSoilAvfxPath, spawnPos, spawnRot, SacredSoilRadius);
        });
        ReplaceStatus(player, SacredSoilZoneStatus, SacredSoilDurationSec);
        sacredSoilRemaining = SacredSoilDurationSec;
        sacredSoilZoneAccum = 0f;
        sacredSoilHotAccum = 0f;
        SyncSacredSoilMembership(sacredSoilCenter.Value);
    }

    private void EndSacredSoil()
    {
        sacredSoilGen++;
        if (sacredSoilVfx != nint.Zero)
        {
            NativeStaticVfx.Remove(sacredSoilVfx);
            sacredSoilVfx = nint.Zero;
        }
        sacredSoilCenter = null;
        sacredSoilRemaining = 0f;
        sacredSoilZoneAccum = 0f;
        sacredSoilHotAccum = 0f;

        if (Plugin.Game is { } game)
        {
            game.Player?.RemoveStatus(SacredSoilZoneStatus);
            foreach (var member in game.World.Party.ActiveMembers())
                if (member.HasStatus(SacredSoilMitStatus))
                    member.RemoveStatus(SacredSoilMitStatus);
        }
    }

    private void TickSacredSoil(float deltaSeconds)
    {
        if (sacredSoilRemaining <= 0f || sacredSoilCenter is not { } center || Plugin.Game is not { } game) return;
        sacredSoilRemaining -= deltaSeconds;
        if (sacredSoilRemaining <= 0f)
        {
            EndSacredSoil();
            return;
        }

        // Responsive enter/leave aura check every 0.2s: inside -> keep 299, outside -> immediately strip 299.
        sacredSoilZoneAccum += deltaSeconds;
        if (sacredSoilZoneAccum >= SacredSoilZonePollSec)
        {
            sacredSoilZoneAccum -= SacredSoilZonePollSec;
            SyncSacredSoilMembership(center);
        }

        // 3.0s HoT tick for members currently inside the dome
        sacredSoilHotAccum += deltaSeconds;
        if (sacredSoilHotAccum >= 3.0f)
        {
            sacredSoilHotAccum -= 3.0f;
            foreach (var member in game.World.Party.ActiveMembers())
                if (member.IsAlive() && InRangePos(center, member, SacredSoilRadius))
                    HealMember(member, SacredSoilHotFraction, "Sacred Soil");
        }
    }

    private static void SyncSacredSoilMembership(Vector3 center)
    {
        if (Plugin.Game is not { } game) return;
        foreach (var member in game.World.Party.ActiveMembers())
        {
            var inside = member.IsAlive() && InRangePos(center, member, SacredSoilRadius);
            if (inside)
            {
                var cur = member.ActiveStatusSnapshot.FirstOrDefault(s => s.StatusId == SacredSoilMitStatus);
                if (cur.StatusId != SacredSoilMitStatus || cur.RemainingTime < 3.5f)
                    RefreshStatusSilent(member, SacredSoilMitStatus, 5f);
            }
            else if (member.HasStatus(SacredSoilMitStatus))
            {
                member.RemoveStatus(SacredSoilMitStatus);
            }
        }
    }

    private static void ApplyAdloquiumShield(SimPlayer player, ulong targetId)
    {
        if (Plugin.Game is not { } game) return;
        var members = game.World.Party.ActiveMembers();
        var target = members.FirstOrDefault(m => (ulong)m.GameObjectId == targetId && m.IsAlive()) ?? player;

        ReplaceStatus(target, GalvanizeStatus, 30f);

        var isCrit = player.HasStatus(RecitationStatus) || Random.Shared.NextDouble() < BaseCritChance;
        if (isCrit)
            ReplaceStatus(target, CatalyzeStatus, 30f);
    }

    private static void ApplyAoeGalvanize(SimPlayer player, uint actionId, ulong targetId)
    {
        var ctx = new ActionContext(actionId, targetId, player, Random.Shared);
        foreach (var member in ActionTargets.Friendly(ctx))
            ReplaceStatus(member, GalvanizeStatus, 30f);
    }

    private static void ResolveDeploymentTactics(SimPlayer player, ulong targetId)
    {
        if (Plugin.Game is not { } game) return;
        var members = game.World.Party.ActiveMembers();
        var source = members.FirstOrDefault(m => (ulong)m.GameObjectId == targetId && m.IsAlive()) ?? player;
        var galvanize = source.ActiveStatusSnapshot.FirstOrDefault(s => s.StatusId == GalvanizeStatus);
        if (galvanize.StatusId != GalvanizeStatus || galvanize.RemainingTime <= 0.1f) return;

        var remaining = galvanize.RemainingTime;
        foreach (var member in members)
        {
            if (ReferenceEquals(member, source) || !member.IsAlive()) continue;
            if (!InRange(source, member, DeployRange)) continue;
            ReplaceStatus(member, GalvanizeStatus, remaining);
        }
    }

    private void StartFeyUnion(SimPlayer player, ulong targetId)
    {
        EndFeyUnion();
        if (ReadFairyGauge() < 10 || Plugin.Game is not { } game) return;
        var members = game.World.Party.ActiveMembers();
        var target = members.FirstOrDefault(m => (ulong)m.GameObjectId == targetId && m.IsAlive()) ?? player;
        feyUnionTargetId = (ulong)target.GameObjectId;
        ReplaceStatusSilent(target, FeyUnionStatus, 15f);
        if (fairyNpc is { IsActive: true, PacketSpawnPending: false })
        {
            fairyNpc.ActorControl.SetTether(FeyUnionTetherId, target.GameObjectId);
            PlayFairySingleTargetAction(target, PetFeyUnion, FeyUnionStatus);
        }
        fairyTickAccum = 0f;
    }

    private void EndFeyUnion()
    {
        if (fairyNpc is { IsActive: true })
            fairyNpc.ActorControl.ClearTether();

        if (feyUnionTargetId != 0 && Plugin.Game is { } game)
        {
            var prev = game.World.Party.ActiveMembers().FirstOrDefault(m => (ulong)m.GameObjectId == feyUnionTargetId);
            prev?.RemoveStatus(FeyUnionStatus);
        }
        feyUnionTargetId = 0;
    }

    private void TickFeyUnion(SimPlayer player)
    {
        if (Plugin.Game is not { } game) { EndFeyUnion(); return; }
        var target = game.World.Party.ActiveMembers().FirstOrDefault(m => (ulong)m.GameObjectId == feyUnionTargetId);
        var origin = fairyNpc is { IsActive: true } ? fairyNpc : (SimCharacter)player;
        if (target == null || !target.IsAlive() || !InRange(origin, target, FairyRange) || !TrySpendFairyGauge(10))
        {
            EndFeyUnion();
            return;
        }

        ReplaceStatusSilent(target, FeyUnionStatus, 15f);
        if (fairyNpc is { IsActive: true, PacketSpawnPending: false })
        {
            fairyNpc.ActorControl.SetTether(FeyUnionTetherId, target.GameObjectId);
            PlayFairySingleTargetAction(target, PetFeyUnion, FeyUnionStatus);
        }
        HealMember(target, FeyUnionHealFraction, "Fey Union");
    }

    private void TickAutoHeal(SimPlayer player)
    {
        if (Plugin.Game is not { } game) return;
        var origin = fairyNpc is { IsActive: true } ? fairyNpc : (SimCharacter)player;
        SimCharacter? best = null;
        float bestRatio = 1f;

        foreach (var member in game.World.Party.ActiveMembers())
        {
            if (!member.IsAlive() || !InRange(origin, member, FairyRange)) continue;
            var proxy = member.Proxy;
            if (proxy == null || !proxy.Exists || proxy.MaxHealth == 0) continue;
            if (proxy.Health >= proxy.MaxHealth) continue;

            var ratio = (float)proxy.Health / proxy.MaxHealth;
            if (ratio < bestRatio)
            {
                bestRatio = ratio;
                best = member;
            }
        }

        if (best == null) return;

        var isSeraph = seraphRemaining > 0f || fairyIsSeraph;
        PlayFairySingleTargetAction(best, isSeraph ? PetSeraphicVeil : PetEmbrace, isSeraph ? SeraphicVeilStatus : (ushort)0);
        HealMember(best, EmbraceHealFraction, isSeraph ? "Seraphic Veil" : "Embrace");
        if (isSeraph)
            ReplaceStatusSilent(best, SeraphicVeilStatus, 12f);
    }

    private static void WriteSeraphTimer(float remainingSeconds)
    {
        if (PlayerJob.Current != JobId.Scholar) return;
        using var edit = JobGaugeEdit.Begin();
        if (edit.Gauge == null) return;
        var ms = (short)Math.Clamp((int)MathF.Ceiling(remainingSeconds * 1000f), 0, 22000);
        if (edit.Gauge->Scholar.SeraphTimer != ms)
            edit.Gauge->Scholar.SeraphTimer = ms;
    }

    private static void ReplaceStatus(SimCharacter target, ushort statusId, float duration)
    {
        target.RemoveStatus(statusId);
        target.AddStatusParam(statusId, 0, duration);
    }

    private static void ReplaceStatusSilent(SimCharacter target, ushort statusId, float duration)
    {
        target.RemoveStatus(statusId);
        target.AddStatus(statusId, duration, stacks: 1, overrideStacks: true, broadcastAddEvent: false);
    }

    // Refreshes an existing status in-place without calling RemoveStatus (avoids "-Sacred Soil" flytext spam).
    private static void RefreshStatusSilent(SimCharacter target, ushort statusId, float duration)
    {
        target.AddStatus(statusId, duration, stacks: 1, overrideStacks: true, broadcastAddEvent: false);
    }

    private static void HealMember(SimCharacter target, float maxHpFraction, string sourceName)
    {
        var proxy = target.Proxy;
        if (proxy == null || !proxy.Exists || proxy.MaxHealth == 0 || proxy.Health >= proxy.MaxHealth) return;
        var amount = Math.Max(1u, (uint)MathF.Round(proxy.MaxHealth * maxHpFraction));
        var nextHp = (uint)Math.Min((ulong)proxy.MaxHealth, (ulong)proxy.Health + amount);
        if (nextHp == proxy.Health) return;
        proxy.SetVitals(nextHp, proxy.MaxHealth);
        DiagnosticLog.Info($"[ScholarFairy] {sourceName} healed {target.DiagnosticName} +{nextHp - proxy.Health} ({nextHp}/{proxy.MaxHealth}).");
    }

    private static byte ReadFairyGauge()
    {
        if (PlayerJob.Current != JobId.Scholar) return 0;
        using var edit = JobGaugeEdit.Begin();
        return edit.Gauge != null ? edit.Gauge->Scholar.FairyGauge : (byte)0;
    }

    private static bool TrySpendFairyGauge(byte cost)
    {
        if (PlayerJob.Current != JobId.Scholar) return false;
        using var edit = JobGaugeEdit.Begin();
        if (edit.Gauge == null || edit.Gauge->Scholar.FairyGauge < cost) return false;
        edit.Gauge->Scholar.FairyGauge = (byte)(edit.Gauge->Scholar.FairyGauge - cost);
        return true;
    }

    private static bool InRange(SimCharacter a, SimCharacter b, float range)
        => InRangePos(a.Position, b, range);

    private static bool InRangePos(Vector3 pos, SimCharacter target, float range)
    {
        var dx = pos.X - target.Position.X;
        var dz = pos.Z - target.Position.Z;
        var reach = range + target.HitboxRadius;
        return dx * dx + dz * dz <= reach * reach;
    }
}
