using System;
using AnoMech.Core.SimObjects;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace AnoMech.Core.UserActions;

// Healer MP simulation (WHM / SCH / AST / SGE):
//  - Owns `simulatedMana` as the single source of truth so out-of-combat server regen (+600/3s)
//    cannot inflate the player's MP inside the local simulator.
//  - Deducts real MP costs read straight from the Action Excel sheet (PrimaryCostType == 3, cost = PrimaryCostValue * 100).
//  - Honours MP-waiving buffs (WHM Thin Air 1217, WHM Freecure 155 on Cure II, SCH Recitation 1896 on GCD heals)
//    — MUST run before JobActionHandler so ClearStatuses hasn't consumed them yet.
//  - Runs in-combat passive MP regen: +200 MP every 3.0s (2% of 10,000 max MP, FFXIV 7.x baseline).
//  - Implements Lucid Dreaming (7562 -> status 1204, 21s): independent 3.0s timer ticking +550 MP x 7 ticks (3,850 MP total).
//  - Implements job MP-restore actions: WHM Assize (+500), SCH Aetherflow (+2,000), AST Astral/Umbral Draw (+2,000),
//    SGE Addersgall spenders Druochole/Kerachole/Ixochole/Taurochole (+700).
internal sealed class HealerMpHandler : IUserActionHandler
{
    private const uint LucidDreamingAction = 7562;
    private const ushort LucidDreamingStatus = 1204;

    private const uint ThinAirAction = 7430;
    private const ushort ThinAirStatus = 1217;
    private const ushort FreecureStatus = 155;
    private const ushort RecitationStatus = 1896;

    private const float TickIntervalSec = 3.0f;
    private const uint DefaultMaxMp = 10000;
    private const uint PassiveRegenPerTick = 200;
    private const uint LucidRegenPerTick = 550;
    private const int LucidTotalTicks = 7;

    private bool initialized;
    private uint simulatedMana = DefaultMaxMp;
    private float passiveTickAccum;
    private float lucidTickAccum;
    private int lucidTicksRemaining;

    public void OnScenarioStart()
    {
        passiveTickAccum = 0f;
        lucidTickAccum = 0f;
        lucidTicksRemaining = 0;

        if (!IsHealer(PlayerJob.Current))
        {
            initialized = false;
            return;
        }

        var proxy = Plugin.Game?.Player?.Proxy;
        var maxMp = proxy is { Exists: true, MaxMana: > 0 } ? proxy.MaxMana : DefaultMaxMp;
        simulatedMana = maxMp;
        initialized = true;
        if (proxy is { Exists: true } && proxy.Mana != simulatedMana)
            proxy.SetMana(simulatedMana, maxMp);
    }

    public void OnAction(ActionType actionType, uint actionId)
    {
        if (actionType != ActionType.Action || !IsHealer(PlayerJob.Current)) return;
        var player = Plugin.Game?.Player;
        if (player == null || !player.IsAlive()) return;
        EnsureInitialized(player);

        // Lucid Dreaming (7562): 21s status (1204), 7 ticks of +550 MP every 3s
        if (actionId == LucidDreamingAction)
        {
            player.RemoveStatus(LucidDreamingStatus);
            player.AddStatusParam(LucidDreamingStatus, 0, 21f);
            lucidTickAccum = 0f;
            lucidTicksRemaining = LucidTotalTicks;
            return;
        }

        // WHM Thin Air (7430): 12s status (1217), next MP-costing spell costs 0 MP
        if (actionId == ThinAirAction)
        {
            player.RemoveStatus(ThinAirStatus);
            player.AddStatusParam(ThinAirStatus, 0, 12f);
            return;
        }

        // Spend MP if the action has an MP cost (PrimaryCostType == 3 in Lumina Action sheet)
        var sheet = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>();
        if (sheet.TryGetRow(actionId, out var row) && row.PrimaryCostType == 3 && row.PrimaryCostValue > 0)
        {
            var cost = (uint)row.PrimaryCostValue * 100u;
            if (IsMpWaived(player, actionId, row.ActionCategory.RowId))
                cost = 0u;

            if (cost > 0u)
                AdjustMana(player, -(int)cost);
        }

        // Job-specific instant MP restores
        var restore = JobMpRestore(actionId);
        if (restore > 0)
            AdjustMana(player, restore);
    }

    public void OnTick(float deltaSeconds)
    {
        if (!IsHealer(PlayerJob.Current))
        {
            initialized = false;
            return;
        }

        var player = Plugin.Game?.Player;
        if (player == null || !player.IsAlive())
        {
            lucidTicksRemaining = 0;
            return;
        }
        EnsureInitialized(player);

        // 1. In-combat passive MP regen: +200 MP every 3.0s
        passiveTickAccum += deltaSeconds;
        if (passiveTickAccum >= TickIntervalSec)
        {
            passiveTickAccum -= TickIntervalSec;
            AdjustMana(player, (int)PassiveRegenPerTick);
        }

        // 2. Lucid Dreaming independent timer: +550 MP every 3.0s (7 ticks over 21s)
        if (lucidTicksRemaining > 0)
        {
            if (!player.HasStatus(LucidDreamingStatus))
            {
                lucidTicksRemaining = 0;
                lucidTickAccum = 0f;
            }
            else
            {
                lucidTickAccum += deltaSeconds;
                if (lucidTickAccum >= TickIntervalSec)
                {
                    lucidTickAccum -= TickIntervalSec;
                    lucidTicksRemaining--;
                    AdjustMana(player, (int)LucidRegenPerTick);
                }
            }
        }

        // 3. Clamp out any real-server out-of-combat +600/3s MP ticks that slip past into the client
        var proxy = player.Proxy;
        if (proxy is { Exists: true } && proxy.Mana != simulatedMana)
        {
            var maxMp = proxy.MaxMana > 0 ? proxy.MaxMana : DefaultMaxMp;
            proxy.SetMana(simulatedMana, maxMp);
        }
    }

    private void EnsureInitialized(SimPlayer player)
    {
        if (initialized) return;
        var proxy = player.Proxy;
        simulatedMana = proxy is { Exists: true, MaxMana: > 0 } ? proxy.MaxMana : DefaultMaxMp;
        initialized = true;
    }

    private static bool IsMpWaived(SimPlayer player, uint actionId, uint actionCategory)
    {
        // WHM Freecure (155) makes Cure II (135) free (takes priority over Thin Air)
        if (actionId == 135 && player.HasStatus(FreecureStatus))
            return true;

        // SCH Recitation (1896) makes Adloquium / Succor / Concitation / Manifestation / Accession free
        if (actionId is 185 or 186 or 37013 or 37015 or 37016 && player.HasStatus(RecitationStatus))
            return true;

        // WHM Thin Air (1217) makes any MP-costing spell (ActionCategory 2) free and is consumed
        if (actionCategory == 2 && player.HasStatus(ThinAirStatus))
        {
            player.RemoveStatus(ThinAirStatus);
            return true;
        }

        return false;
    }

    private static int JobMpRestore(uint actionId) => actionId switch
    {
        3571 => 500,                                // WHM Assize (5%)
        166 => 2000,                                // SCH Aetherflow (20%)
        37017 or 37018 => 2000,                     // AST Astral Draw / Umbral Draw (20%)
        24296 or 24298 or 24299 or 24303 => 700,    // SGE Druochole / Kerachole / Ixochole / Taurochole (7%)
        _ => 0,
    };

    private void AdjustMana(SimPlayer player, int delta)
    {
        var proxy = player.Proxy;
        if (proxy == null || !proxy.Exists) return;
        var maxMp = proxy.MaxMana > 0 ? proxy.MaxMana : DefaultMaxMp;
        var next = (uint)Math.Clamp((long)simulatedMana + delta, 0L, maxMp);
        simulatedMana = next;
        if (proxy.Mana != next)
            proxy.SetMana(next, maxMp);
    }

    private static bool IsHealer(JobId job)
        => job is JobId.WhiteMage or JobId.Scholar or JobId.Astrologian or JobId.Sage;
}
