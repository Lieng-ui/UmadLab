using System;
using Dalamud.Bindings.ImGui;

namespace AnoMech.Scenarios.Umad.P3Full;

public sealed class UmadP3FullSettingsWindow
{
    public UmadP3FullStateOverrides Overrides { get; } = new();

    private static readonly string[] TetherPriorityLabels = ["随机", "DHT (D1-4 > H1-2 > MT > ST)", "DHT (D1-4 > H1-2 > ST > MT)", "DTH (D1-4 > MT > ST > H1-2)", "THD (MT > ST > H1-2 > D1-4)", "TDH (MT > ST > D1-4 > H1-2)", "HDT (H1-2 > D1-4 > MT > ST)", "HTD (H1-2 > MT > ST > D1-4)"];
    private static readonly string[] MtBossLabels = ["MT小艾(ST卡奥斯)", "MT卡奥斯(ST小艾)"];
    private static readonly string[] ThunderSoloLabels = ["MT 单吃两下", "ST 单吃两下"];
    private static readonly string[] ThunderSwapLabels = ["MT -> ST 换T", "ST -> MT 换T"];
    private static readonly string[] TankLbLabels = ["MT 开 TLB", "ST 开 TLB"];

    public void Draw()
    {
        // 自身麻将序号 is intentionally not exposed: the number is always rolled randomly.
        if (SettingsGrid.Begin("##umad_p3full"))
        {
            var cd = Overrides.CountdownSeconds;
            SettingsGrid.Row("开怪倒数 (s)");
            SettingsGrid.ItemWidth(220);
            if (ImGui.SliderFloat("##p3full_cd", ref cd, 0f, 15f, "%.0f s"))
                Overrides.CountdownSeconds = MathF.Round(cd);

            var prioIdx = (int)Overrides.TetherPriority;
            SettingsGrid.Row("二运接线优先级");
            SettingsGrid.ItemWidth(220);
            if (ImGui.Combo("##p3full_tether_prio", ref prioIdx, TetherPriorityLabels, TetherPriorityLabels.Length))
                Overrides.TetherPriority = (BlackHoleTetherPriority)prioIdx;

            var chaosDelay = Overrides.ChaosKillDelayAfterBigBangSec;
            SettingsGrid.Row("顶起后卡奥斯击杀 (s)");
            SettingsGrid.ItemWidth(220);
            if (ImGui.SliderFloat("##p3full_chaos_delay", ref chaosDelay, 5.0f, 25.0f, "+%.1f s"))
                Overrides.ChaosKillDelayAfterBigBangSec = MathF.Round(chaosDelay * 10f) / 10f;

            var exDelay = Overrides.ExdeathKillDelayAfterChaosSec;
            SettingsGrid.Row("卡奥斯死后小艾击杀 (s)");
            SettingsGrid.ItemWidth(220);
            if (ImGui.SliderFloat("##p3full_ex_delay", ref exDelay, 2.0f, 9.5f, "+%.1f s"))
                Overrides.ExdeathKillDelayAfterChaosSec = MathF.Round(exDelay * 10f) / 10f;

            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);
            ImGui.Spacing();

            SettingsGrid.Row("双神拉怪距离");
            if (ImGui.SmallButton("恢复默认##p3full_reset_follow"))
                Overrides.ResetBossFollowDefaults();

            var stopOffset = Overrides.BossFollowStopOffset;
            SettingsGrid.Row("Boss 停步距离");
            SettingsGrid.ItemWidth(220);
            if (ImGui.SliderFloat("##p3full_follow_stop", ref stopOffset,
                    UmadP3FullStateOverrides.MinBossFollowStopOffset,
                    UmadP3FullStateOverrides.MaxBossFollowStopOffset, "+%.1f y"))
                Overrides.SetBossFollowStopOffset(stopOffset);
            DrawBossFollowTooltip(isStop: true, Overrides.BossFollowStopOffset);

            var chaseOffset = Overrides.BossFollowChaseOffset;
            SettingsGrid.Row("Boss 追击距离");
            SettingsGrid.ItemWidth(220);
            if (ImGui.SliderFloat("##p3full_follow_chase", ref chaseOffset,
                    UmadP3FullStateOverrides.MinBossFollowChaseOffset,
                    UmadP3FullStateOverrides.MaxBossFollowChaseOffset, "+%.1f y"))
                Overrides.SetBossFollowChaseOffset(chaseOffset);
            DrawBossFollowTooltip(isStop: false, Overrides.BossFollowChaseOffset);

            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);
            ImGui.Spacing();

            SettingsGrid.Row("仇恨与暴雷死刑");
            if (ImGui.SmallButton("恢复默认##p3full_reset_tank"))
                Overrides.ResetTankAndThunderDefaults();

            var lbUser = (int)Overrides.TankLbUser;
            SettingsGrid.Row("一运坦克 LB");
            SettingsGrid.ItemWidth(220);
            if (ImGui.Combo("##p3full_tlb_user", ref lbUser, TankLbLabels, TankLbLabels.Length))
                Overrides.TankLbUser = (P3TankLbUser)lbUser;

            var d1Mt = (int)Overrides.Decisive1MtBoss;
            SettingsGrid.Row("1决战仇恨");
            SettingsGrid.ItemWidth(220);
            if (ImGui.Combo("##p3full_d1_mt", ref d1Mt, MtBossLabels, MtBossLabels.Length))
                Overrides.SetDecisive1MtBoss((P3TankTargetBoss)d1Mt);

            var d2Mt = (int)Overrides.Decisive2MtBoss;
            SettingsGrid.Row("2决战仇恨");
            SettingsGrid.ItemWidth(220);
            if (ImGui.Combo("##p3full_d2_mt", ref d2Mt, MtBossLabels, MtBossLabels.Length))
                Overrides.SetDecisive2MtBoss((P3TankTargetBoss)d2Mt);

            var t1 = (int)Overrides.Thunder1Solo;
            SettingsGrid.Row("1暴雷 (一运)");
            SettingsGrid.ItemWidth(220);
            if (ImGui.Combo("##p3full_t1", ref t1, ThunderSoloLabels, ThunderSoloLabels.Length))
                Overrides.SetThunder1Solo((P3ThunderSoloTank)t1);

            var t2 = (int)Overrides.Thunder2Swap;
            SettingsGrid.Row("2暴雷 (麻将后)");
            SettingsGrid.ItemWidth(220);
            if (ImGui.Combo("##p3full_t2", ref t2, ThunderSwapLabels, ThunderSwapLabels.Length))
                Overrides.Thunder2Swap = (P3ThunderSwapOrder)t2;

            var t3 = (int)Overrides.Thunder3Swap;
            SettingsGrid.Row("3暴雷 (2决战后)");
            SettingsGrid.ItemWidth(220);
            if (ImGui.Combo("##p3full_t3", ref t3, ThunderSwapLabels, ThunderSwapLabels.Length))
                Overrides.Thunder3Swap = (P3ThunderSwapOrder)t3;

            var t4 = (int)Overrides.Thunder4Solo;
            SettingsGrid.Row("4暴雷 (二运1)");
            SettingsGrid.ItemWidth(220);
            if (ImGui.Combo("##p3full_t4", ref t4, ThunderSoloLabels, ThunderSoloLabels.Length))
                Overrides.SetThunder4Solo((P3ThunderSoloTank)t4);

            var t5 = (int)Overrides.Thunder5Swap;
            SettingsGrid.Row("5暴雷 (二运2)");
            SettingsGrid.ItemWidth(220);
            if (ImGui.Combo("##p3full_t5", ref t5, ThunderSwapLabels, ThunderSwapLabels.Length))
                Overrides.Thunder5Swap = (P3ThunderSwapOrder)t5;

            SettingsGrid.End();
        }

        ImGui.TextDisabled("注：1/4暴雷自动互斥");
        ImGui.Separator();

        var cheat = Overrides.EnableCheatSheet;
        if (ImGui.Checkbox("开启P3小抄##umadp3full_cheat", ref cheat))
            Overrides.EnableCheatSheet = cheat;
    }

    internal static void DrawBossFollowTooltip(bool isStop, float offset)
    {
        if (!ImGui.IsItemHovered()) return;
        var chaosCenterDist = 6.5f + offset;
        var exdeathCenterDist = 4.3f + offset;
        if (isStop)
        {
            ImGui.SetTooltip(
                $"在 Boss 与坦克目标圈边缘之和的基础上增加停步距离（默认 +{UmadP3FullStateOverrides.DefaultBossFollowStopOffset:F1} y，可在 ±2.0 y 内微调）。\n" +
                $"当前实际中心距：卡奥斯 {chaosCenterDist:F1} y / 小艾 {exdeathCenterDist:F1} y");
        }
        else
        {
            ImGui.SetTooltip(
                $"坦克离开超过该距离后 Boss 开始追击（默认 +{UmadP3FullStateOverrides.DefaultBossFollowChaseOffset:F1} y，可在 ±2.0 y 内微调）。\n" +
                $"当前触发中心距：卡奥斯 {chaosCenterDist:F1} y / 小艾 {exdeathCenterDist:F1} y");
        }
    }
}
