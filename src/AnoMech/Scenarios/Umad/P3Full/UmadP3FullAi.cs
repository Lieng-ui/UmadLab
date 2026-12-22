using System;
using System.Numerics;
using AnoMech.Core;
using AnoMech.Core.Game.Ai;
using AnoMech.Core.Game.Party;
using AnoMech.Core.SimObjects;
using AnoMech.Scenarios.Umad.P3LimitCut;
using static AnoMech.Scenarios.Umad.UmadConstants;
using static AnoMech.Scenarios.Umad.P3Full.UmadP3FullState;

namespace AnoMech.Scenarios.Umad.P3Full;

public sealed class UmadP3FullAi : IScenarioAi<UmadP3FullState>
{
    public string Name => "CN PF Full P3 (一运+二运黑洞完整)";

    private const float T0 = UmadP3FullScenario.PreTargetableDurationSec;
    private const float LcBase = UmadP3FullScenario.LimitCutBaseSec;
    private const float ThunderClearDistance = 10f;
    private const float ThunderClearanceInterval = 0.4f;

    private readonly UmadP3FullBlackHoleAi blackHoleAi = new();
    private UmadP3FullState state = null!;
    private SimWorld world = null!;
    private (Vector2 Center, float Rotation)? implosionChaos;

    private float Hold => SpotHeading(state.FireSpot);

    public void Run(UmadP3FullState stateParam, SimWorld worldParam)
    {
        state = stateParam;
        world = worldParam;
        implosionChaos = null;
        var ai = new AiManager(world);
        var cd = state.CountdownSeconds;

        ai.Move(0.1f, OpenerPrepSpots, jitter: 0.2f);
        ai.Move(cd + T0 - 0.8f, DecisiveBattleSpots, jitter: 0.15f);
        ai.Move(cd + T0 + 4.2f, BowelsCenterSpots, jitter: 0.2f);
        ai.Move(cd + T0 + 26.2f, PullExdeathAndPreShortSpots, jitter: 0.15f, sprint: true);
        ai.Move(cd + T0 + 34.8f, ShortDebuffSpots, jitter: 0.12f, sprint: true);
        ai.Move(cd + T0 + 43.2f, ThunderTbSpots, jitter: 0.15f, sprint: true);
        ai.Move(cd + T0 + 54.6f, PreImplosionSpots, jitter: 0.15f, sprint: true);
        ai.Move(cd + T0 + 59.5f, () => DodgeImplosion(0), jitter: 0.1f);
        ai.Move(cd + T0 + 64.6f, () => DodgeImplosion(1), jitter: 0.1f);
        ai.Move(cd + T0 + 66.52f, LongDebuffSpots, jitter: 0.08f, sprint: true);

        ai.Move(cd + T0 + 70.2f, PreLimitCutStackSpots, jitter: 0.12f, sprint: true);
        ai.Move(cd + T0 + LcBase + 4.2f, UmbraBaitOut, arrivalTime: cd + T0 + LcBase + 7.4f, sprint: true);
        ai.Move(cd + T0 + LcBase + 8.3f, TanksIntoVacuumStack, arrivalTime: cd + T0 + LcBase + 11.8f);
        ai.Move(cd + T0 + LcBase + 8.4f, UmbraBaitBack, arrivalTime: cd + T0 + LcBase + 12.6f, sprint: true);
        world.Events.Add(cd + T0 + LcBase + 14.94f, UseTankLimitBreakIfSelectedTankIsBot);
        world.Events.Add(cd + T0 + LcBase + 15.30f, FaceForVacuumWave);
        ai.Move(cd + T0 + LcBase + 17.5f, StackForCyclones, arrivalTime: cd + T0 + LcBase + 19.6f);
        ai.Move(cd + T0 + LcBase + 20.15f, LimitCutChargeSpots, jitter: 0.08f, sprint: true);

        ai.Move(cd + T0 + LcBase + 33.40f, () => PostLcThunderClear(state.Thunder2FirstTank, state.Thunder2SecondTank), sprint: true);
        world.Events.Add(cd + T0 + LcBase + 33.40f, () => TankOntoExdeath(state.Thunder2FirstTank));
        ai.Move(cd + T0 + LcBase + 38.80f, () => SwapPostLcThunderTanks(state.Thunder2FirstTank, state.Thunder2SecondTank), sprint: true);
        SchedulePostLcThunderClearance(cd + T0 + LcBase + 36.5f, cd + T0 + LcBase + 38.80f, cd + T0 + LcBase + 40.45f, cd + T0 + LcBase + 41.70f, state.Thunder2FirstTank, state.Thunder2SecondTank);
        ai.Move(cd + T0 + LcBase + 42.4f, PostLcDecisiveSpots, jitter: 0.12f, sprint: true);
        ai.Move(cd + T0 + LcBase + 43.55f, PostLcDecisiveSpots, jitter: 0.08f, sprint: true);
        ai.Move(cd + T0 + LcBase + 50.85f, () => PostLcThunderClear(state.Thunder3FirstTank, state.Thunder3SecondTank), sprint: true);
        world.Events.Add(cd + T0 + LcBase + 50.85f, () => TankOntoExdeath(state.Thunder3FirstTank));
        ai.Move(cd + T0 + LcBase + 56.05f, () => SwapPostLcThunderTanks(state.Thunder3FirstTank, state.Thunder3SecondTank), sprint: true);
        SchedulePostLcThunderClearance(cd + T0 + LcBase + 53.8f, cd + T0 + LcBase + 56.05f, cd + T0 + LcBase + 57.70f, cd + T0 + LcBase + 59.00f, state.Thunder3FirstTank, state.Thunder3SecondTank);
        blackHoleAi.RunAt(state.BlackHole, world, cd + T0 + UmadP3FullScenario.BlackHoleBaseSec, state.BuildBlackHolePrioritySeats(), state.Decisive2ChaosTank, state.Decisive2ExdeathTank, state.BossFollowStopOffset);
    }

    private static Vector2 Flat(Vector3 v) => new(v.X, v.Z);

    private IAiMove OpenerPrepSpots()
    {
        var coords = new Vector2?[8];
        coords[(int)state.Decisive1ChaosTank] = new Vector2(-12.0f, 0.0f);
        coords[(int)state.Decisive1ExdeathTank] = new Vector2(12.0f, 0.0f);
        coords[(int)PartyRole.RegenHealer] = new Vector2(4.0f, 1.0f);
        coords[(int)PartyRole.ShieldHealer] = new Vector2(-5.5f, 2.0f);
        coords[(int)PartyRole.MeleeDpsA] = new Vector2(-7.5f, 1.0f);
        coords[(int)PartyRole.MeleeDpsB] = new Vector2(-8.0f, -3.5f);
        coords[(int)PartyRole.PhysRangedDps] = new Vector2(6.5f, 1.0f);
        coords[(int)PartyRole.CasterDps] = new Vector2(11.5f, 0.0f);
        return AiMove.Create(coords).NaturalOrder();
    }

    private IAiMove DecisiveBattleSpots()
    {
        var coords = new Vector2?[8];
        coords[(int)state.Decisive1ChaosTank] = new Vector2(-14.0f, 0.0f);
        coords[(int)state.Decisive1ExdeathTank] = new Vector2(5.0f, 0.0f);
        coords[(int)PartyRole.RegenHealer] = new Vector2(4.0f, 0.5f);
        coords[(int)PartyRole.ShieldHealer] = new Vector2(-5.5f, 2.0f);
        coords[(int)PartyRole.MeleeDpsA] = new Vector2(-8.0f, 0.8f);
        coords[(int)PartyRole.MeleeDpsB] = new Vector2(-8.2f, -4.5f);
        coords[(int)PartyRole.PhysRangedDps] = new Vector2(6.5f, 0.8f);
        coords[(int)PartyRole.CasterDps] = new Vector2(11.5f, 0.0f);
        return AiMove.Create(coords).NaturalOrder();
    }

    private IAiMove BowelsCenterSpots()
    {
        var coords = new Vector2?[8];
        coords[(int)state.Decisive1ChaosTank] = new Vector2(MathF.Min(4.8f + state.BossFollowStopOffset, 10.5f), -0.4f);
        coords[(int)state.Decisive1ExdeathTank] = new Vector2(-MathF.Min(5.0f + state.BossFollowStopOffset, 9.5f), 0.4f);
        coords[(int)PartyRole.RegenHealer] = new Vector2(2.0f, 2.0f);
        coords[(int)PartyRole.ShieldHealer] = new Vector2(-2.0f, 2.0f);
        coords[(int)PartyRole.MeleeDpsA] = new Vector2(-2.5f, -2.5f);
        coords[(int)PartyRole.MeleeDpsB] = new Vector2(2.5f, -2.5f);
        coords[(int)PartyRole.PhysRangedDps] = new Vector2(0.0f, 3.5f);
        coords[(int)PartyRole.CasterDps] = new Vector2(0.0f, -3.5f);
        return AiMove.Create(coords).NaturalOrder();
    }

    private IAiMove PullExdeathAndPreShortSpots()
    {
        var coords = BuildCheeseDebuffCoords();
        coords[(int)state.Decisive1ChaosTank] = OnCircle2(SpotHeading(state.FireSpot), 15.8f);
        coords[(int)state.Decisive1ExdeathTank] = OnCircle2(SpotHeading(state.WaterSpot), MathF.Min(17.5f + state.BossFollowStopOffset, 18.8f));
        return AiMove.Create(coords).NaturalOrder();
    }

    private IAiMove ShortDebuffSpots()
        => AiMove.Create(BuildCheeseDebuffCoords()).NaturalOrder();

    private Vector2?[] BuildCheeseDebuffCoords()
    {
        var coords = new Vector2?[8];
        var fHead = SpotHeading(state.FireSpot);
        var stackSpot = OnCircle2(fHead, 15.8f);
        var spreadOffset = 55f * MathF.PI / 180f;
        var supSpot = OnCircle2(fHead + spreadOffset, 9.2f);
        var dpsSpot = OnCircle2(fHead - spreadOffset, 9.2f);
        foreach (var role in Enum.GetValues<PartyRole>())
        {
            if (role == state.FireSupport) coords[(int)role] = supSpot;
            else if (role == state.FireDps) coords[(int)role] = dpsSpot;
            else coords[(int)role] = stackSpot;
        }
        return coords;
    }

    private IAiMove ThunderTbSpots()
    {
        var coords = new Vector2?[8];
        var exdeathPos = state.Objects.Exdeath is { } ex
            ? new Vector2(ex.Position.X, ex.Position.Z)
            : OnCircle2(SpotHeading(state.WaterSpot), 12.8f);
        var tbSpot = exdeathPos.LengthSquared() > 1f
            ? exdeathPos - Vector2.Normalize(exdeathPos) * 1.4f
            : OnCircle2(SpotHeading(state.WaterSpot), 11.4f);
        var safeSpot = OnCircle2(SpotHeading(state.FireSpot), 15.2f);
        foreach (var role in Enum.GetValues<PartyRole>())
            coords[(int)role] = role == state.Thunder1SoloTank ? tbSpot : safeSpot;
        return AiMove.Create(coords).NaturalOrder();
    }

    private IAiMove PreImplosionSpots()
    {
        var coords = new Vector2?[8];
        var fHead = SpotHeading(state.FireSpot);
        var anchor = OnCircle2(fHead, 10.5f);
        var mtSpot = OnCircle2(fHead + 15f * MathF.PI / 180f, 15.5f);
        foreach (var role in Enum.GetValues<PartyRole>())
            coords[(int)role] = role == state.Decisive1ChaosTank ? mtSpot : anchor;
        return AiMove.Create(coords).NaturalOrder();
    }

    private IAiMove DodgeImplosion(int hitIndex)
    {
        var boss = state.Objects.Chaos;
        if (boss is null) return PreImplosionSpots();
        if (hitIndex == 0 || implosionChaos is null)
            implosionChaos = (new Vector2(boss.Position.X, boss.Position.Z), boss.Rotation);

        var (c, rot) = implosionChaos.Value;
        var baseAxis = rot + (state.ImplosionAttack == ActionId.LongitudinalImplosion ? 0f : MathF.PI / 2f);
        var safeAngle = hitIndex == 0 ? baseAxis + MathF.PI / 2f : baseAxis;
        var spot = PickInBoundsSafeSpot(c, safeAngle);

        var coords = new Vector2?[8];
        foreach (var role in Enum.GetValues<PartyRole>())
            coords[(int)role] = spot;
        return AiMove.Create(coords).NaturalOrder();
    }

    private static Vector2 PickInBoundsSafeSpot(Vector2 center, float angle)
    {
        var dirA = new Vector2(MathF.Sin(angle), MathF.Cos(angle));
        var dirB = -dirA;
        var candA = center + dirA * 4.0f;
        var candB = center + dirB * 4.0f;
        var chosen = candA.LengthSquared() <= candB.LengthSquared() ? candA : candB;
        if (chosen.Length() > 17.5f) chosen = Vector2.Normalize(chosen) * 17.5f;
        return chosen;
    }

    private IAiMove LongDebuffSpots()
    {
        var coords = new Vector2?[8];
        var stackSpot = OnCircle2(SpotHeading(state.FireSpot), 15.8f);
        var fHead = SpotHeading(state.FireSpot);
        var spreadOffset = 55f * MathF.PI / 180f;
        var supSpot = OnCircle2(fHead + spreadOffset, 9.2f);
        var dpsSpot = OnCircle2(fHead - spreadOffset, 9.2f);
        foreach (var role in Enum.GetValues<PartyRole>())
        {
            if (role == state.FireSupport) coords[(int)role] = supSpot;
            else if (role == state.FireDps) coords[(int)role] = dpsSpot;
            else coords[(int)role] = stackSpot;
        }
        return AiMove.Create(coords).NaturalOrder();
    }

    private Vector2 VacuumStackSpot(int slot)
    {
        var spread = OnCircle2(Hold + MathF.PI / 2f, (slot % 4 - 1.5f) * 1.0f) + OnCircle2(Hold, slot / 4 * 1.0f);
        return OnCircle2(Hold, 7.2f) + spread;
    }

    private IAiMove PreLimitCutStackSpots()
    {
        var coords = new Vector2?[8];
        coords[(int)state.Decisive1ChaosTank] = OnCircle2(Hold, MathF.Min(14.5f + state.BossFollowStopOffset, 17.5f)) - OnCircle2(Hold + MathF.PI / 2f, 1.5f);
        coords[(int)state.Decisive1ExdeathTank] = OnCircle2(Hold, MathF.Min(17.2f + state.BossFollowStopOffset, 18.8f)) + OnCircle2(Hold + MathF.PI / 2f, 1.8f);
        for (var slot = 2; slot < 8; slot++)
            coords[slot] = VacuumStackSpot(slot);
        return AiMove.Create(coords).NaturalOrder();
    }

    private IAiMove UmbraBaitOut()
        => AiMove.Single(state.BaitRole, OnCircle2(Hold + MathF.PI, 17.7f));

    private IAiMove TanksIntoVacuumStack()
    {
        var coords = new Vector2?[8];
        coords[(int)PartyRole.OffTank] = VacuumStackSpot((int)PartyRole.OffTank);
        coords[(int)PartyRole.MainTank] = VacuumStackSpot((int)PartyRole.MainTank);
        return AiMove.Create(coords).NaturalOrder();
    }

    private IAiMove UmbraBaitBack()
        => AiMove.Single(state.BaitRole, VacuumStackSpot((int)state.BaitRole));

    private void UseTankLimitBreakIfSelectedTankIsBot()
    {
        var lbRole = state.TankLbRole;
        if (world.Party.Get(lbRole) is not { } tank) return;
        if (!world.Party.IsBotDriven(tank)) return;
        world.Party.UseLimitBreak(lbRole);
    }

    private void FaceForVacuumWave()
    {
        if (state.Objects.Exdeath is not { } exdeath) return;
        for (var slot = 0; slot < 8; slot++)
        {
            var member = world.Party.Get(slot);
            if (member is null || !member.IsAlive() || member is not ISimPartyMember pm) continue;
            if (!world.Party.IsBotDriven(member)) continue;
            var away = member.Position - exdeath.Position;
            member.Face(state.Winds[pm.Role] == Wind.Headwind ? member.Position + away : exdeath.Position);
        }
    }

    private IAiMove StackForCyclones()
    {
        var away = state.Objects.Exdeath is { } exdeath && exdeath.Position.LengthSquared() > 1f
            ? MathF.Atan2(-exdeath.Position.X, -exdeath.Position.Z)
            : Hold + MathF.PI;
        var centre = OnCircle2(away, 4.8f);
        var coords = new Vector2?[8];
        for (var slot = 0; slot < 8; slot++)
            coords[slot] = centre + OnCircle2(away + MathF.PI / 2f, (slot % 3 - 1f) * 0.9f) + OnCircle2(away, (slot / 3) * 0.9f);
        return AiMove.Create(coords).NaturalOrder();
    }

    private IAiMove LimitCutChargeSpots()
    {
        var coords = new Vector2?[8];
        for (var k = 0; k < 8; k++)
            coords[(int)state.Numbers[k]] = OnCircle2(state.SafeHeading(k), 19.0f);
        return AiMove.Create(coords).NaturalOrder();
    }

    private IAiMove PostLcThunderClear(PartyRole firstTank, PartyRole secondTank)
    {
        var coords = new Vector2?[8];
        var exPos = state.Objects.Exdeath is { } ex
            ? Flat(ex.Position)
            : (world.Party.Get(firstTank) is { } ft ? Flat(ft.Position) : OnCircle2(Hold, 8.0f));
        var toCenter = exPos.LengthSquared() > 1f ? Vector2.Normalize(-exPos) : new Vector2(0f, 1f);
        var standby = exPos + toCenter * 10.5f;
        if (standby.Length() > 18.5f) standby = Vector2.Normalize(standby) * 18.5f;
        coords[(int)secondTank] = standby;
        for (var slot = 2; slot < 8; slot++)
        {
            var baseSpot = exPos + toCenter * 12.5f;
            var perp = new Vector2(-toCenter.Y, toCenter.X);
            var spot = baseSpot + perp * ((slot % 3 - 1) * 1.5f) + toCenter * ((slot / 3) * 1.4f);
            if (spot.Length() > 18.5f) spot = Vector2.Normalize(spot) * 18.5f;
            coords[slot] = spot;
        }
        return AiMove.Create(coords).NaturalOrder();
    }

    private void TankOntoExdeath(PartyRole firstTank)
    {
        if (state.Objects.Exdeath is not { } exdeath) return;
        if (world.Party.Get(firstTank) is not { } tank || !tank.IsAlive() || !world.Party.IsBotDriven(tank)) return;
        (tank as ISimPartyMember)?.UseSprint(5.0f);
        tank.MoveTo(new Vector3(exdeath.Position.X, 0f, exdeath.Position.Z), speed: AiManager.SprintSpeed);
    }

    private IAiMove SwapPostLcThunderTanks(PartyRole firstTank, PartyRole secondTank)
    {
        var a = world.Party.Get(firstTank);
        var b = world.Party.Get(secondTank);
        if (a is null || b is null) return AiMove.Create().NaturalOrder();
        var exPos = state.Objects.Exdeath is { } ex ? Flat(ex.Position) : Flat(a.Position);
        var toCenter = exPos.LengthSquared() > 1f ? Vector2.Normalize(-exPos) : new Vector2(0f, 1f);
        var retreat = exPos + toCenter * 13.0f;
        if (retreat.Length() > 18.5f) retreat = Vector2.Normalize(retreat) * 18.5f;
        var coords = new Vector2?[8];
        coords[(int)secondTank] = exPos;
        coords[(int)firstTank] = retreat;
        return AiMove.Create(coords).NaturalOrder();
    }

    private void SchedulePostLcThunderClearance(float fromTime, float swapStart, float swapLand, float toTime, PartyRole firstTank, PartyRole secondTank)
    {
        for (var t = fromTime; t < swapStart; t += ThunderClearanceInterval)
            world.Events.Add(t, () => EnforceThunderClearanceOnce(firstTank, secondTank));
        for (var t = swapLand; t <= toTime; t += ThunderClearanceInterval)
            world.Events.Add(t, () => EnforceThunderClearanceOnce(secondTank, null));
    }

    private void EnforceThunderClearanceOnce(PartyRole first, PartyRole? second)
    {
        if (state.Objects.Exdeath is not { } exdeath || !exdeath.IsAlive()) return;
        var bossPos = Flat(exdeath.Position);
        var firstMember = world.Party.Get(first);
        var firstAlive = firstMember is not null && firstMember.IsAlive();
        var firstPos = firstAlive ? Flat(firstMember!.Position) : Vector2.Zero;
        var firstAtBoss = firstAlive && (firstPos - bossPos).LengthSquared() <= 36f;

        if (second is { } secondRole
            && world.Party.Get(secondRole) is { } secondMember && secondMember.IsAlive()
            && world.Party.IsBotDriven(secondMember))
        {
            var secondPos = Flat(secondMember.Position);
            var bossDistSq = (secondPos - bossPos).LengthSquared();
            var firstDistSq = firstAtBoss ? (secondPos - firstPos).LengthSquared() : float.PositiveInfinity;
            if (bossDistSq < ThunderClearDistance * ThunderClearDistance || firstDistSq < ThunderClearDistance * ThunderClearDistance)
            {
                var toCenter = bossPos.LengthSquared() > 1f ? Vector2.Normalize(-bossPos) : new Vector2(0f, 1f);
                var anchor = firstAtBoss && Vector2.Dot(firstPos - bossPos, toCenter) > 0f ? firstPos : bossPos;
                var seat = anchor + toCenter * 10.5f;
                if (seat.LengthSquared() > 18.5f * 18.5f)
                    seat = Vector2.Normalize(seat) * 18.5f;
                (secondMember as ISimPartyMember)?.UseSprint(2.0f);
                secondMember.MoveTo(new Vector3(seat.X, 0f, seat.Y), speed: AiManager.SprintSpeed);
            }
        }

        for (var i = 0; i < 8; i++)
        {
            var role = (PartyRole)i;
            if (role == first || (second is { } sec && role == sec)) continue;
            if (world.Party.Get(i) is not { } member || !member.IsAlive() || !world.Party.IsBotDriven(member)) continue;
            var memberPos = Flat(member.Position);
            var bossDistSq = (memberPos - bossPos).LengthSquared();
            var firstDistSq = firstAtBoss ? (memberPos - firstPos).LengthSquared() : float.PositiveInfinity;
            if (bossDistSq >= ThunderClearDistance * ThunderClearDistance && firstDistSq >= ThunderClearDistance * ThunderClearDistance) continue;
            var primary = firstDistSq < bossDistSq ? firstPos : bossPos;
            var secondary = firstDistSq < bossDistSq ? bossPos : (firstAtBoss ? firstPos : bossPos);
            var target = PickThunderSafeSpot(primary, secondary, memberPos, 11.5f);
            (member as ISimPartyMember)?.UseSprint(2.0f);
            member.MoveTo(new Vector3(target.X, 0f, target.Y), speed: AiManager.SprintSpeed);
        }
    }

    private static Vector2 PickThunderSafeSpot(Vector2 primary, Vector2 secondary, Vector2 current, float minDist)
    {
        var maxRadius = 18.5f;
        var maxRadiusSq = maxRadius * maxRadius;
        var minClearSq = ThunderClearDistance * ThunderClearDistance;
        var offset = current - primary;
        var baseDir = offset.LengthSquared() > 1e-4f
            ? Vector2.Normalize(offset)
            : (primary.LengthSquared() > 1f ? Vector2.Normalize(-primary) : new Vector2(0f, 1f));

        bool IsValid(Vector2 p) =>
            p.LengthSquared() <= maxRadiusSq
            && Vector2.DistanceSquared(p, primary) >= minClearSq
            && Vector2.DistanceSquared(p, secondary) >= minClearSq;

        var direct = primary + baseDir * minDist;
        if (IsValid(direct))
            return direct;

        for (var step = 1; step <= 5; step++)
        {
            var angle = step * (MathF.PI / 6f);
            var candL = primary + RotateVec(baseDir, angle) * minDist;
            var candR = primary + RotateVec(baseDir, -angle) * minDist;
            var okL = IsValid(candL);
            var okR = IsValid(candR);
            if (okL && okR)
                return Vector2.DistanceSquared(candL, current) <= Vector2.DistanceSquared(candR, current) ? candL : candR;
            if (okL) return candL;
            if (okR) return candR;
        }

        var toCenter = primary.LengthSquared() > 1f ? Vector2.Normalize(-primary) : new Vector2(0f, 1f);
        var inward = primary + toCenter * minDist;
        if (Vector2.DistanceSquared(inward, secondary) < minClearSq)
        {
            var secToCenter = secondary.LengthSquared() > 1f ? Vector2.Normalize(-secondary) : toCenter;
            inward = secondary + secToCenter * minDist;
        }
        return inward.LengthSquared() <= maxRadiusSq ? inward : Vector2.Normalize(inward) * maxRadius;
    }

    private static Vector2 RotateVec(Vector2 v, float radians)
    {
        var cos = MathF.Cos(radians);
        var sin = MathF.Sin(radians);
        return new Vector2(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos);
    }

    private IAiMove PostLcDecisiveSpots()
    {
        var chaosPos = state.Objects.Chaos is { } ch ? Flat(ch.Position) : OnCircle2(Hold, 6.0f);
        var exdeathPos = state.Objects.Exdeath is { } ex ? Flat(ex.Position) : OnCircle2(Hold + MathF.PI / 2f, 6.0f);
        if (chaosPos.Length() > 17.5f) chaosPos = Vector2.Normalize(chaosPos) * 17.5f;

        // 决战判定为“最靠近卡奥斯的4人拿A(卡奥斯)buff，其余4人拿B(小艾)buff”：
        // 卡奥斯侧4人紧贴卡奥斯，小艾侧4人确保至少远离卡奥斯 10~11.5y，避免2暴雷把双Boss拉近后拿错buff
        Vector2 exdeathSideSpot;
        var diff = exdeathPos - chaosPos;
        if (diff.LengthSquared() >= 100f)
        {
            exdeathSideSpot = exdeathPos.Length() > 17.5f ? Vector2.Normalize(exdeathPos) * 17.5f : exdeathPos;
        }
        else
        {
            var awayDir = diff.LengthSquared() > 0.25f
                ? Vector2.Normalize(diff)
                : (chaosPos.LengthSquared() > 0.25f ? Vector2.Normalize(-chaosPos) : new Vector2(0f, 1f));
            exdeathSideSpot = chaosPos + awayDir * 11.5f;
            if (exdeathSideSpot.Length() > 17.5f)
            {
                var toCenterDir = chaosPos.LengthSquared() > 0.25f ? Vector2.Normalize(-chaosPos) : new Vector2(0f, 1f);
                exdeathSideSpot = chaosPos + toCenterDir * 11.5f;
                if (exdeathSideSpot.Length() > 17.5f)
                    exdeathSideSpot = Vector2.Normalize(exdeathSideSpot) * 17.5f;
            }
        }

        var coords = new Vector2?[8];
        foreach (var role in Enum.GetValues<PartyRole>())
        {
            var isChaosSide = role == state.Decisive2ChaosTank || role is PartyRole.ShieldHealer or PartyRole.MeleeDpsA or PartyRole.MeleeDpsB;
            coords[(int)role] = isChaosSide ? chaosPos : exdeathSideSpot;
        }
        return AiMove.Create(coords).NaturalOrder();
    }
}
