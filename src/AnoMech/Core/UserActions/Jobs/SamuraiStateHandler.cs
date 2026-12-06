using System;
using System.Text;
using AnoMech.Core;
using AnoMech.Core.Native.Implementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Gauge;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace AnoMech.Core.UserActions.Jobs;

// Samurai's Sen (Setsu/Getsu/Ka bitfield) and Kaeshi (Tsubame-gaeshi mirror) — the non-scalar
// state a plain ResourceGauge can't hold. Sen count drives the Iaijutsu button
// (1→Higanbana, 2→Tenka Goken, 3→Midare Setsugekka) via GetAdjustedActionId; Kaeshi drives the
// Tsubame-gaeshi mirror. Kenki, statuses, and Meditation stay in the JobActions data table.
//
// This is the reference example for a per-job state handler: gate on job, switch on the executed
// action id, write the gauge struct through a JobGaugeEdit, and combo-gate anything the sheet marks a combo
// bonus (read PRE-advance combo via PlayerCombo — so state handlers run before ActionEffectHandler).
internal sealed unsafe class SamuraiStateHandler : IUserActionHandler
{
    public void OnAction(ActionType actionType, uint actionId)
    {
        if (actionType != ActionType.Action) return;
        if (PlayerJob.Current != JobId.Samurai) return;

        var player = Plugin.Game?.Player;
        bool meikyo = player?.HasStatus(1233) == true;   // Meikyo Shisui, 3 stacks

        bool gainer = actionId is 7480 or 7481 or 7482 or 7484 or 7485;
        bool comboOk = Combo(actionId);
        bool viaMeikyo = gainer && !comboOk && meikyo;   // Meikyo waives the combo requirement

        int before = GetLocalStatusParam(1233);
        var diagIai = actionId is 7487 or 7488 or 7489 or 36965 or 36966 or 25781 or 25782;
        uint adjBefore = 0;
        if (diagIai)
        {
            var amBefore = ActionManager.Instance();
            if (amBefore != null) adjBefore = amBefore->GetAdjustedActionId(7867);
        }

        {
            using var edit = JobGaugeEdit.Begin();
            var jgm = edit.Gauge;
            if (jgm == null) return;

            byte kaeshiBefore = (byte)jgm->Samurai.Kaeshi;
            byte senBefore = (byte)jgm->Samurai.SenFlags;

            switch (actionId)
            {
                // Sen generators — on a valid combo finisher, or with Meikyo Shisui up:
                case 7480 when comboOk || viaMeikyo: jgm->Samurai.SenFlags |= SenFlags.Setsu; break;   // Yukikaze
                case 7481 when comboOk || viaMeikyo: jgm->Samurai.SenFlags |= SenFlags.Getsu; break;   // Gekko
                case 7482 when comboOk || viaMeikyo: jgm->Samurai.SenFlags |= SenFlags.Ka;    break;   // Kasha
                case 7484 when comboOk || viaMeikyo: jgm->Samurai.SenFlags |= SenFlags.Getsu; break;   // Mangetsu (AoE)
                case 7485 when comboOk || viaMeikyo: jgm->Samurai.SenFlags |= SenFlags.Ka;    break;   // Oka (AoE)
                // Iaijutsu — arm the Kaeshi mirror and spend the Sen. The icon the client shows comes
                // from the "Kaeshi ready" status JobActionHandler applies per iaijutsu (3852 / 4216 /
                // 4217 / 4218), not from this byte. Clear any prior Tsubame-gaeshi ready status before
                // JobActionHandler grants the new one.
                case 7489: jgm->Samurai.Kaeshi = KaeshiAction.Higanbana; jgm->Samurai.SenFlags = SenFlags.None; break;   // Higanbana
                case 7488: ClearTsubameReady(player); jgm->Samurai.Kaeshi = KaeshiAction.Goken;      jgm->Samurai.SenFlags = SenFlags.None; break; // Tenka Goken
                case 7487: ClearTsubameReady(player); jgm->Samurai.Kaeshi = KaeshiAction.Setsugekka; jgm->Samurai.SenFlags = SenFlags.None; break; // Midare Setsugekka
                case 36965: ClearTsubameReady(player); jgm->Samurai.Kaeshi = KaeshiAction.Goken;      jgm->Samurai.SenFlags = SenFlags.None; break; // Tendo Goken
                case 36966: ClearTsubameReady(player); jgm->Samurai.Kaeshi = KaeshiAction.Setsugekka; jgm->Samurai.SenFlags = SenFlags.None; break; // Tendo Setsugekka
                case 25781: jgm->Samurai.Kaeshi = KaeshiAction.Namikiri; break;   // Ogi Namikiri (no Sen)
                case 7495: jgm->Samurai.SenFlags = SenFlags.None; break;          // Hagakure (converts Sen → Kenki)
                // Kaeshi: Namikiri is independent of Tsubame-gaeshi ready statuses (3852 / 4216 / 4217 / 4218).
                case 25782:
                    jgm->Samurai.Kaeshi = default;
                    break;
                // Tsubame-gaeshi mirrors consume the Tsubame-gaeshi ready status without clearing Kaeshi: Namikiri.
                case 16484 or 16485 or 16486 or 36967 or 36968:
                    if (jgm->Samurai.Kaeshi != KaeshiAction.Namikiri)
                        jgm->Samurai.Kaeshi = default;
                    ClearTsubameReady(player);
                    break;
            }

            if (actionId is 7487 or 7488 or 7489 or 36965 or 36966 or 25781)
            {
                DiagnosticLog.Info(
                    $"[umadenc kaeshi] action=0x{actionId:X} senBefore={senBefore} " +
                    $"kaeshiBefore={kaeshiBefore} kaeshiAfter={(byte)jgm->Samurai.Kaeshi} " +
                    $"has3852={player?.HasStatus(3852) == true} has4216={player?.HasStatus(4216) == true} " +
                    $"has4218={player?.HasStatus(4218) == true}");
            }

            // Meikyo waives the combo, and the tooltip keeps the buffs it would have granted: Gekko /
            // Mangetsu still apply Fugetsu, Kasha / Oka still apply Fuka. The stack itself is spent by
            // JobActionHandler -> JobActions.ClearStatuses ([1233] = AnyWeaponskill), not here.
            if (viaMeikyo && player is { } p)
            {
                switch (actionId)
                {
                    case 7481 or 7484: p.AddStatus(1298, 40f); break;
                    case 7482 or 7485: p.AddStatus(1299, 40f); break;
                }

                // Meikyo makes the weaponskill count as a combo finisher, so its Kenki bonus lands too.
                int kenkiGain = actionId == 7480 ? 15 : 10;
                jgm->Samurai.Kenki = (byte)Math.Min(100, jgm->Samurai.Kenki + kenkiGain);
            }
        }

        if (diagIai)
        {
            var amAfter = ActionManager.Instance();
            var adjAfter = amAfter != null ? amAfter->GetAdjustedActionId(7867) : 0;
            DiagnosticLog.Info($"[sam-diag onaction] action=0x{actionId:X} adj7867={adjBefore}->{adjAfter} sim3856={player?.HasStatus(3856) == true}");
        }

        int after = GetLocalStatusParam(1233);
        if (meikyo || viaMeikyo || gainer || actionId == 7499)
        {
            DiagnosticLog.Info(
                $"[umadenc meikyo] action=0x{actionId:X} combo={comboOk} viaMeikyo={viaMeikyo} " +
                $"stacksBefore={before} stacksAfter={after} call={++meikyoCalls}");
        }
    }

    private uint lastAdj7867;

    public void OnScenarioStart() => lastAdj7867 = 0;

    public void OnTick(float deltaSeconds)
    {
        if (PlayerJob.Current != JobId.Samurai) { lastAdj7867 = 0; return; }
        var am = ActionManager.Instance();
        if (am == null) return;
        var adj = am->GetAdjustedActionId(7867);
        if (adj == lastAdj7867) return;
        var prev = lastAdj7867;
        lastAdj7867 = adj;

        var mode = Plugin.Game?.Mode?.ToString() ?? "None";
        var jgm = JobGaugeManager.Instance();
        byte sen = jgm != null ? (byte)jgm->Samurai.SenFlags : (byte)0;
        byte kaeshi = jgm != null ? (byte)jgm->Samurai.Kaeshi : (byte)0;
        byte med = jgm != null ? jgm->Samurai.MeditationStacks : (byte)0;
        var sim3856 = Plugin.Game?.Player?.HasStatus(3856) == true;
        var bc = (BattleChara*)(Plugin.ObjectTable.LocalPlayer?.Address ?? 0);
        var ps = UIState.Instance();
        var bcLvl = bc != null ? bc->Level : (byte)0;
        var curLvl = ps != null ? ps->PlayerState.CurrentLevel : (short)0;
        var syncLvl = ps != null ? ps->PlayerState.SyncedLevel : (short)0;
        DiagnosticLog.Info(
            $"[sam-diag adj7867] {prev} -> {adj} mode={mode} sen={sen} kaeshi={kaeshi} med={med} sim3856={sim3856} " +
            $"lvl={bcLvl}/{curLvl}/{syncLvl} statuses=[{DumpLiveStatuses(bc)}]");
    }

    private static string DumpLiveStatuses(BattleChara* bc)
    {
        if (bc == null) return "null";
        var sb = new StringBuilder();
        var statuses = bc->StatusManager.Status;
        for (var i = 0; i < statuses.Length && i < 60; i++)
        {
            var s = statuses[i];
            if (s.StatusId == 0) continue;
            if (sb.Length > 0) sb.Append(',');
            sb.Append($"{i}:{s.StatusId}(p={s.Param},r={s.RemainingTime:F1},src=0x{s.SourceObject.ObjectId:X})");
        }
        return sb.ToString();
    }

    private static int meikyoCalls;

    private static void ClearTsubameReady(AnoMech.Core.SimObjects.SimPlayer? player)
    {
        if (player is not { } pl) return;
        pl.RemoveStatus(3852);   // Kaeshi: Goken ready
        pl.RemoveStatus(4216);   // Kaeshi: Setsugekka ready
        pl.RemoveStatus(4217);   // Tendo Kaeshi: Goken ready
        pl.RemoveStatus(4218);   // Tendo Kaeshi: Setsugekka ready
    }

    private static int GetLocalStatusParam(uint statusId)
    {
        var lp = Plugin.ObjectTable.LocalPlayer;
        if (lp == null) return -1;
        foreach (var s in lp.StatusList)
            if (s.StatusId == statusId)
                return s.Param;
        return 0;
    }

    private static bool Combo(uint actionId) => PlayerCombo.IsActiveContinuation(actionId);
}
