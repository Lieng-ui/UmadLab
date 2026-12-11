using System;
using AnoMech.Core.Native.Implementations;
using AnoMech.Core.SimObjects;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Gauge;

namespace AnoMech.Core.UserActions.Jobs;

// Reaper's Enshroud state machine, Arcane Circle Immortal Sacrifice generation, Soul Reaver /
// Executioner weaponskill cancellation, Communio Perfectio gating, and enemy Death's Design.
// Scalar Soul / Shroud / LemureShroud / VoidShroud spends and procs stay in JobActions.
internal sealed unsafe class ReaperStateHandler : IUserActionHandler
{
    private const uint ShadowOfDeath = 24378, WhorlOfDeath = 24379;
    private const uint Gibbet = 24382, Gallows = 24383, Guillotine = 24384, PlentifulHarvest = 24385;
    private const uint Enshroud = 24394, VoidReaping = 24395, CrossReaping = 24396, GrimReaping = 24397, Communio = 24398;
    private const uint ArcaneCircle = 24405;
    private const uint ExecutionersGibbet = 36970, ExecutionersGallows = 36971, ExecutionersGuillotine = 36972;

    private const ushort DeathsDesign = 2586;
    private const ushort SoulReaver = 2587;
    private const ushort EnhancedVoidReaping = 2590, EnhancedCrossReaping = 2591;
    private const ushort ImmortalSacrifice = 2592, Enshrouded = 2593, CircleOfSacrifice = 2600;
    private const ushort Oblatio = 3857, Executioner = 3858, PerfectioOcculta = 3859, PerfectioParata = 3860;

    private const ushort EnshroudMs = 30000;
    private const float DeathsDesignAddSeconds = 30f, DeathsDesignMaxSeconds = 60f;
    private const float ImmortalSacrificeSeconds = 30f, PerfectioParataSeconds = 30f;
    private const int PartyCircleStacks = 7;
    private const float PartyCircleTickSeconds = 0.35f;

    private static readonly AnyWeaponskillPredicate AnyWeaponskill = new();
    private static readonly AnyGcdPredicate AnyGcd = new();

    private int circlePendingStacks;
    private float circleTickTimer;

    public void OnScenarioStart()
    {
        circlePendingStacks = 0;
        circleTickTimer = 0f;
    }

    public void OnAction(ActionType actionType, uint actionId, ulong targetId)
    {
        if (actionType != ActionType.Action || PlayerJob.Current != JobId.Reaper || Plugin.Game?.Player is not { } player)
            return;

        if (player.HasStatus(CircleOfSacrifice) && AnyGcd.Matches(actionId))
        {
            player.RemoveStatus(CircleOfSacrifice);
            player.AddStatus(ImmortalSacrifice, ImmortalSacrificeSeconds, stacks: 1);
        }

        if (AnyWeaponskill.Matches(actionId))
        {
            if (actionId is not (Gibbet or Gallows or Guillotine) && player.HasStatus(SoulReaver))
                player.RemoveStatus(SoulReaver);
            if (actionId is not (ExecutionersGibbet or ExecutionersGallows or ExecutionersGuillotine) && player.HasStatus(Executioner))
                player.RemoveStatus(Executioner);
        }

        switch (actionId)
        {
            case Enshroud:
                {
                    using var edit = JobGaugeEdit.Begin();
                    if (edit.Gauge != null)
                    {
                        var g = &edit.Gauge->Reaper;
                        g->LemureShroud = 5;
                        g->VoidShroud = 0;
                        g->EnshroudedTimeRemaining = EnshroudMs;
                    }
                    player.RemoveStatus(EnhancedVoidReaping);
                    player.RemoveStatus(EnhancedCrossReaping);
                    break;
                }

            case VoidReaping or CrossReaping or GrimReaping:
                {
                    using var edit = JobGaugeEdit.Begin();
                    if (edit.Gauge != null && edit.Gauge->Reaper.LemureShroud == 0)
                        EndEnshroud(&edit.Gauge->Reaper, player);
                    break;
                }

            case Communio:
                {
                    using var edit = JobGaugeEdit.Begin();
                    if (edit.Gauge != null)
                        EndEnshroud(&edit.Gauge->Reaper, player);
                    if (player.HasStatus(PerfectioOcculta))
                    {
                        player.RemoveStatus(PerfectioOcculta);
                        player.RemoveStatus(PerfectioParata);
                        player.AddStatusParam(PerfectioParata, 0, PerfectioParataSeconds);
                    }
                    break;
                }

            case ArcaneCircle:
                circlePendingStacks = PartyCircleStacks;
                circleTickTimer = PartyCircleTickSeconds;
                break;

            case PlentifulHarvest:
                circlePendingStacks = 0;
                circleTickTimer = 0f;
                player.RemoveStatus(ImmortalSacrifice);
                break;

            case ShadowOfDeath or WhorlOfDeath:
                ApplyDeathsDesign(player, actionId, targetId);
                break;
        }
    }

    public void OnTick(float deltaSeconds)
    {
        if (PlayerJob.Current != JobId.Reaper || Plugin.Game?.Player is not { } player)
            return;

        if (circlePendingStacks > 0)
        {
            circleTickTimer -= deltaSeconds;
            while (circlePendingStacks > 0 && circleTickTimer <= 0f)
            {
                circleTickTimer += PartyCircleTickSeconds;
                circlePendingStacks--;
                player.AddStatus(ImmortalSacrifice, ImmortalSacrificeSeconds, stacks: 1);
            }
        }

        var live = JobGaugeManager.Instance();
        if (live == null) return;
        var g = live->Reaper;
        if ((g.EnshroudedTimeRemaining > 0 || g.LemureShroud > 0 || g.VoidShroud > 0)
            && (!player.HasStatus(Enshrouded) || g.EnshroudedTimeRemaining == 0))
        {
            using var edit = JobGaugeEdit.Begin();
            if (edit.Gauge != null)
                EndEnshroud(&edit.Gauge->Reaper, player);
        }
    }

    private static void EndEnshroud(ReaperGauge* g, SimPlayer player)
    {
        g->EnshroudedTimeRemaining = 0;
        g->LemureShroud = 0;
        g->VoidShroud = 0;
        player.RemoveStatus(Enshrouded);
        player.RemoveStatus(EnhancedVoidReaping);
        player.RemoveStatus(EnhancedCrossReaping);
        player.RemoveStatus(Oblatio);
    }

    private static void ApplyDeathsDesign(SimPlayer player, uint actionId, ulong targetId)
    {
        var enemies = ActionTargets.Hostile(new ActionContext(actionId, targetId, player, Random.Shared));
        foreach (var enemy in enemies)
        {
            var remaining = enemy.FindStatus(DeathsDesign)?.RemainingTime ?? 0f;
            var next = MathF.Min(remaining + DeathsDesignAddSeconds, DeathsDesignMaxSeconds);
            enemy.RemoveStatus(DeathsDesign);
            enemy.AddStatusParam(DeathsDesign, 0, next).ShownAsFrom(player);
            Plugin.Multiplayer?.ReportAppliedEnemyStatus([enemy], DeathsDesign, next, 0);
        }
    }
}
